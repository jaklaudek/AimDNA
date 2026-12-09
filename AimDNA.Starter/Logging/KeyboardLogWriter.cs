using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace AimDNA.Starter;

/// <summary>
/// Producer-consumer keyboard log: frames queued from WndProc, flushed to CSV about once per second.
/// </summary>
internal sealed class KeyboardLogWriter : IDisposable
{
    private readonly ConcurrentQueue<KeyboardFrame> _queue = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _worker;
    private readonly object _ioLock = new();

    private FileStream? _fileStream;
    private GZipStream? _gzipStream;
    private StreamWriter? _writer;
    private string? _filePath;
    private bool _headerWritten;
    private bool _sessionActive;
    private Guid _sessionGuid;
    private bool _fileCommitted;

    public KeyboardLogWriter(string logsDirectory)
    {
        LogsDirectory = logsDirectory;
        Directory.CreateDirectory(logsDirectory);
        _worker = Task.Run(ConsumeLoopAsync);
    }

    public string LogsDirectory { get; }

    public bool IsSessionActive => _sessionActive;

    public void StartSession(Guid sessionGuid)
    {
        lock (_ioLock)
        {
            if (_sessionActive)
            {
                return;
            }

            _sessionGuid = sessionGuid;
            _filePath = null;
            _headerWritten = false;
            _fileCommitted = false;
            _sessionActive = true;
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
            FlushQueueLocked();
            CloseWriterLocked();
        }
    }

    public void Enqueue(ushort vkey, byte state)
    {
        if (!_sessionActive)
        {
            return;
        }

        var frame = new KeyboardFrame(
            TimestampQpc: Stopwatch.GetTimestamp(),
            VKey: vkey,
            State: state);

        _queue.Enqueue(frame);
    }

    private async Task ConsumeLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            await FlushAsync().ConfigureAwait(false);
            await Task.Delay(1000, _cts.Token).ConfigureAwait(false);
        }
    }

    private async Task FlushAsync()
    {
        if (_queue.IsEmpty)
        {
            return;
        }

        await Task.Run(() =>
        {
            lock (_ioLock)
            {
                FlushQueueLocked();
            }
        }).ConfigureAwait(false);
    }

    private void OpenFileLocked()
    {
        if (_fileCommitted)
        {
            return;
        }

        _filePath = Path.Combine(
            LogsDirectory,
            $"keyboard_log_{_sessionGuid:N}_{DateTime.UtcNow:yyyyMMdd_HHmmss}.csv.gz");

        _fileStream = new FileStream(_filePath, FileMode.Create, FileAccess.Write, FileShare.Read);
        _gzipStream = new GZipStream(_fileStream, CompressionLevel.Optimal, leaveOpen: false);
        _writer = new StreamWriter(
            _gzipStream,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            NewLine = "\n"
        };
        _fileCommitted = true;
    }

    private void FlushQueueLocked()
    {
        if (_queue.IsEmpty)
        {
            return;
        }

        OpenFileLocked();
        var w = _writer;
        if (w is null)
        {
            return;
        }

        if (!_headerWritten)
        {
            w.WriteLine("TimestampQpc,VKey,State");
            _headerWritten = true;
        }

        while (_queue.TryDequeue(out var frame))
        {
            w.Write(frame.TimestampQpc.ToString(CultureInfo.InvariantCulture));
            w.Write(',');
            w.Write(frame.VKey.ToString(CultureInfo.InvariantCulture));
            w.Write(',');
            w.WriteLine(frame.State.ToString(CultureInfo.InvariantCulture));
        }

        w.Flush();
    }

    private void CloseWriterLocked()
    {
        if (_writer is null)
        {
            return;
        }

        try
        {
            _writer.Flush();
            _writer.Dispose();
        }
        catch
        {
            // Ignore.
        }

        _writer = null;
        _gzipStream = null;
        _fileStream = null;
        _fileCommitted = false;
        _filePath = null;
        _headerWritten = false;
    }

    public void Dispose()
    {
        _cts.Cancel();
        try
        {
            _worker.Wait(2000);
        }
        catch (AggregateException)
        {
            // Ignore.
        }

        lock (_ioLock)
        {
            _sessionActive = false;
            FlushQueueLocked();
            CloseWriterLocked();
            while (_queue.TryDequeue(out _)) { }
        }

        _cts.Dispose();
    }
}
