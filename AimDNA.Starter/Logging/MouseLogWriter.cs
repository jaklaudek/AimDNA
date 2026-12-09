using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;

namespace AimDNA.Starter;

/// <summary>
/// MYSZ v4 writer (<see cref="MouseLogFormat"/>). The capture thread is the only producer
/// (<see cref="TryWrite"/>: no locks, no allocation); a dedicated writer thread drains the ring,
/// adds a QPC↔UTC anchor every second and writes CRC-checked chunks.
/// </summary>
internal sealed class MouseLogWriter : IDisposable
{
    private const int RingCapacity = 1 << 18;
    private const int ChunkBytes = 128 * 1024;
    private const int MaxChunkAgeMs = 1000;
    private const int ClockAnchorIntervalMs = 1000;

    private readonly SpscRing<MouseSample> _ring = new(RingCapacity);
    private readonly byte[] _chunk = new byte[ChunkBytes];
    private readonly object _ioLock = new();
    private readonly Thread _writerThread;
    private readonly ManualResetEventSlim _stop = new(false);

    private FileStream? _fileStream;
    private GZipStream? _gzipStream;
    private string? _filePath;
    private bool _fileCommitted;
    private int _chunkLength;
    private int _chunkRecords;
    private long _chunkStartedQpc;
    private long _lastAnchorQpc;
    private long _droppedWritten;
    private string _metadataJson = "{}";
    private Func<string>? _metadataFactory;
    private long _headerDelayQpc;

    private volatile bool _sessionActive;
    private long _epochStartMs;
    private long _qpcStart;
    private long _dropped;
    private long _samplesAccepted;

    public MouseLogWriter(string? logsDirectory = null)
    {
        var logsDir = string.IsNullOrWhiteSpace(logsDirectory)
            ? AimDNA.Ingest.AppDataPaths.File("logs")
            : logsDirectory;
        Directory.CreateDirectory(logsDir);
        LogsDirectory = logsDir;
        _writerThread = new Thread(WriterLoop)
        {
            IsBackground = true,
            Name = "AimDNA mouse log writer",
            Priority = ThreadPriority.BelowNormal
        };
        _writerThread.Start();
    }

    public string LogsDirectory { get; }

    public bool IsSessionActive => _sessionActive;

    /// <summary>Current logging session id (share with keyboard log for fusion).</summary>
    public Guid SessionGuid { get; private set; }

    public string? CurrentFilePath => _fileCommitted ? _filePath : null;

    /// <summary>Samples accepted into the ring this session (producer-side counter).</summary>
    public long SamplesAccepted => Volatile.Read(ref _samplesAccepted);

    /// <summary>Samples lost because the ring was full this session.</summary>
    public long DroppedSamples => Volatile.Read(ref _dropped);

    public void StartSession(string? metadataJson = null) => StartSession(metadataJson, null, 0);

    /// <summary>
    /// Starts a session whose header metadata is built by <paramref name="metadataFactory"/> on the writer thread when
    /// the file is created — no earlier than <paramref name="headerDelayMs"/> after start (samples wait in the ring),
    /// so it can include measurements from the start of the session.
    /// </summary>
    public void StartSession(Func<string> metadataFactory, int headerDelayMs) =>
        StartSession(null, metadataFactory, headerDelayMs);

    private void StartSession(string? metadataJson, Func<string>? metadataFactory, int headerDelayMs)
    {
        lock (_ioLock)
        {
            if (_sessionActive)
            {
                return;
            }

            _metadataFactory = metadataFactory;
            _headerDelayQpc = Math.Max(0, headerDelayMs) * Stopwatch.Frequency / 1000;

            while (_ring.TryDequeue(out _)) { }
            SessionGuid = Guid.NewGuid();
            RawInputInterop.GetSystemTimePreciseAsFileTime(out var fileTime);
            _qpcStart = Stopwatch.GetTimestamp();
            _epochStartMs = MouseLogFormat.FileTimeToUnixMs(fileTime);
            _metadataJson = string.IsNullOrWhiteSpace(metadataJson) ? "{}" : metadataJson;
            _filePath = null;
            _fileCommitted = false;
            _chunkLength = 0;
            _chunkRecords = 0;
            _lastAnchorQpc = 0;
            _droppedWritten = 0;
            Volatile.Write(ref _dropped, 0);
            Volatile.Write(ref _samplesAccepted, 0);
            _sessionActive = true;
        }
    }

    /// <summary>Producer entry point — call only from the single capture thread.</summary>
    public void TryWrite(in MouseSample sample)
    {
        if (!_sessionActive)
        {
            return;
        }

        if (_ring.TryEnqueue(in sample))
        {
            Volatile.Write(ref _samplesAccepted, _samplesAccepted + 1);
        }
        else
        {
            Volatile.Write(ref _dropped, _dropped + 1);
        }
    }

    public void StopSession()
    {
        lock (_ioLock)
        {
            if (!_sessionActive)
            {
                return;
            }

            _sessionActive = false;
            DrainLocked(force: true);
            CloseFileLocked();
        }
    }

    private void WriterLoop()
    {
        while (!_stop.Wait(20))
        {
            lock (_ioLock)
            {
                if (_sessionActive)
                {
                    DrainLocked(force: false);
                }
            }
        }
    }

    private void DrainLocked(bool force)
    {
        if (!_fileCommitted && !force && Stopwatch.GetTimestamp() - _qpcStart < _headerDelayQpc)
        {
            return;
        }

        while (_ring.TryDequeue(out var sample))
        {
            EnsureFileLocked();
            if (_chunkRecords == 0)
            {
                _chunkStartedQpc = Stopwatch.GetTimestamp();
            }

            MouseLogFormat.WriteMouse(_chunk.AsSpan(_chunkLength), in sample);
            _chunkLength += MouseLogFormat.RecordSize;
            _chunkRecords++;
            if (_chunkLength + (3 * MouseLogFormat.RecordSize) > _chunk.Length)
            {
                FlushChunkLocked();
            }
        }

        if (!_fileCommitted)
        {
            return;
        }

        var now = Stopwatch.GetTimestamp();
        var freq = Stopwatch.Frequency;
        if (force || (now - _lastAnchorQpc) * 1000L / freq >= ClockAnchorIntervalMs)
        {
            AppendClockAnchorLocked();
        }

        var dropped = DroppedSamples;
        if (dropped != _droppedWritten)
        {
            MouseLogFormat.WriteValueRecord(_chunk.AsSpan(_chunkLength), MouseLogFormat.KindOverflow, now, dropped);
            _chunkLength += MouseLogFormat.RecordSize;
            _chunkRecords++;
            _droppedWritten = dropped;
        }

        if (_chunkRecords > 0 && (force || (now - _chunkStartedQpc) * 1000L / freq >= MaxChunkAgeMs))
        {
            FlushChunkLocked();
        }
    }

    private void AppendClockAnchorLocked()
    {
        if (_chunkRecords == 0)
        {
            _chunkStartedQpc = Stopwatch.GetTimestamp();
        }

        // Read both clocks back-to-back; QPC taken after the FILETIME so the anchor errs late, not early.
        RawInputInterop.GetSystemTimePreciseAsFileTime(out var fileTime);
        var qpc = Stopwatch.GetTimestamp();
        MouseLogFormat.WriteValueRecord(_chunk.AsSpan(_chunkLength), MouseLogFormat.KindClockAnchor, qpc, fileTime);
        _chunkLength += MouseLogFormat.RecordSize;
        _chunkRecords++;
        _lastAnchorQpc = qpc;
    }

    private void EnsureFileLocked()
    {
        if (_fileCommitted)
        {
            return;
        }

        if (_metadataFactory is not null)
        {
            try
            {
                var json = _metadataFactory();
                _metadataJson = string.IsNullOrWhiteSpace(json) ? "{}" : json;
            }
            catch (Exception ex)
            {
                _metadataJson = System.Text.Json.JsonSerializer.Serialize(new { MetadataError = ex.Message });
            }

            _metadataFactory = null;
        }

        _filePath = Path.Combine(
            LogsDirectory,
            $"mouse_log_{SessionGuid:N}_{DateTime.UtcNow:yyyyMMdd_HHmmss}.mll.gz");
        _fileStream = new FileStream(
            _filePath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 64 * 1024,
            FileOptions.SequentialScan);
        _gzipStream = new GZipStream(_fileStream, CompressionLevel.Fastest, leaveOpen: false);

        Span<byte> header = stackalloc byte[4 + 1 + 8 + 8 + 8 + 16 + 4];
        "MYSZ"u8.CopyTo(header);
        header[4] = MouseLogFormat.Version;
        BinaryPrimitives.WriteInt64LittleEndian(header[5..], Stopwatch.Frequency);
        BinaryPrimitives.WriteInt64LittleEndian(header[13..], _epochStartMs);
        BinaryPrimitives.WriteInt64LittleEndian(header[21..], _qpcStart);
        SessionGuid.TryWriteBytes(header[29..]);
        var meta = Encoding.UTF8.GetBytes(_metadataJson);
        BinaryPrimitives.WriteInt32LittleEndian(header[45..], meta.Length);
        _gzipStream.Write(header);
        _gzipStream.Write(meta);
        _fileCommitted = true;
        AppendClockAnchorLocked();
    }

    private void FlushChunkLocked()
    {
        if (_chunkRecords == 0 || _gzipStream is null)
        {
            return;
        }

        Span<byte> chunkHeader = stackalloc byte[16];
        var payload = _chunk.AsSpan(0, _chunkLength);
        BinaryPrimitives.WriteUInt32LittleEndian(chunkHeader, MouseLogFormat.ChunkMagic);
        BinaryPrimitives.WriteInt32LittleEndian(chunkHeader[4..], _chunkRecords);
        BinaryPrimitives.WriteInt32LittleEndian(chunkHeader[8..], _chunkLength);
        BinaryPrimitives.WriteUInt32LittleEndian(chunkHeader[12..], MouseLogFormat.Crc32(payload));
        _gzipStream.Write(chunkHeader);
        _gzipStream.Write(payload);
        _gzipStream.Flush();
        _fileStream?.Flush(flushToDisk: false);
        _chunkLength = 0;
        _chunkRecords = 0;
    }

    private void CloseFileLocked()
    {
        if (!_fileCommitted)
        {
            return;
        }

        try
        {
            FlushChunkLocked();
            _gzipStream?.Dispose();
        }
        catch
        {
            // Ignore close errors; the last complete chunk is still readable.
        }

        _gzipStream = null;
        _fileStream = null;
        _fileCommitted = false;
        _filePath = null;
    }

    public void Dispose()
    {
        _stop.Set();
        _writerThread.Join(2000);
        StopSession();
        _stop.Dispose();
    }
}
