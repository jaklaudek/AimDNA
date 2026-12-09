using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace AimDNA.Starter;

/// <summary>One raw mouse report as captured by <see cref="RawMouseCaptureThread"/>.</summary>
internal struct MouseSample
{
    /// <summary>QPC assigned to this report (spread backwards from the batch read time).</summary>
    public long Qpc;
    public int DeltaX;
    public int DeltaY;
    public ushort ButtonFlags;
    public ushort ButtonData;
    /// <summary>QPC of the GetRawInputBuffer read minus <see cref="Qpc"/>.</summary>
    public uint ReadDeltaQpc;
    public uint BatchSeq;
    public ushort BatchSize;
    public byte DeviceId;
}

/// <summary>
/// MYSZ v4 (.mll.gz): gzip stream of
/// header = "MYSZ", u8 version=4, i64 qpcFrequency, i64 epochStartMs, i64 qpcStart, 16B session GUID,
///          i32 metadataLength, UTF-8 JSON metadata;
/// then chunks = u32 "CHNK", u32 recordCount, u32 payloadBytes, u32 crc32(payload), payload of 32-byte records.
/// Record: u8 kind, u8 deviceId, u16 batchSize, u32 batchSeq, i64 qpc, then kind-specific 16 bytes:
///   kind 1 (mouse)    i32 dx, i32 dy, u16 buttonFlags, u16 buttonData, u32 readDeltaQpc
///   kind 2 (clock)    i64 FILETIME UTC from GetSystemTimePreciseAsFileTime at <c>qpc</c>, 8 B zero
///   kind 3 (overflow) i64 total samples dropped because the ring was full, 8 B zero
/// v2/v3 (36-byte flat frames) remain readable.
/// </summary>
internal static class MouseLogFormat
{
    public const byte Version = 4;
    public const int RecordSize = 32;
    public const uint ChunkMagic = 0x4B4E4843; // "CHNK" little-endian
    public const byte KindMouse = 1;
    public const byte KindClockAnchor = 2;
    public const byte KindOverflow = 3;

    public static void WriteMouse(Span<byte> dst, in MouseSample s)
    {
        dst[0] = KindMouse;
        dst[1] = s.DeviceId;
        BinaryPrimitives.WriteUInt16LittleEndian(dst[2..], s.BatchSize);
        BinaryPrimitives.WriteUInt32LittleEndian(dst[4..], s.BatchSeq);
        BinaryPrimitives.WriteInt64LittleEndian(dst[8..], s.Qpc);
        BinaryPrimitives.WriteInt32LittleEndian(dst[16..], s.DeltaX);
        BinaryPrimitives.WriteInt32LittleEndian(dst[20..], s.DeltaY);
        BinaryPrimitives.WriteUInt16LittleEndian(dst[24..], s.ButtonFlags);
        BinaryPrimitives.WriteUInt16LittleEndian(dst[26..], s.ButtonData);
        BinaryPrimitives.WriteUInt32LittleEndian(dst[28..], s.ReadDeltaQpc);
    }

    public static void WriteValueRecord(Span<byte> dst, byte kind, long qpc, long value)
    {
        dst[..RecordSize].Clear();
        dst[0] = kind;
        BinaryPrimitives.WriteInt64LittleEndian(dst[8..], qpc);
        BinaryPrimitives.WriteInt64LittleEndian(dst[16..], value);
    }

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[i] = c;
        }

        return table;
    }

    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return ~crc;
    }

    public static long FileTimeToUnixMs(long fileTimeUtc) => (fileTimeUtc - 116444736000000000L) / 10_000L;
}

internal sealed record MouseLogContents(
    byte Version,
    long StopwatchFrequency,
    long QpcStart,
    long? EpochStartMs,
    Guid SessionGuid,
    string? MetadataJson,
    List<MouseFrame> Frames,
    List<(long Qpc, long FileTimeUtc)> ClockAnchors,
    long DroppedSamples,
    int CorruptChunks);

internal static class MouseLogReader
{
    public static MouseLogContents Read(string path)
    {
        using var file = File.OpenRead(path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var br = new BinaryReader(gzip);

        var magic = Encoding.ASCII.GetString(br.ReadBytes(4));
        if (!string.Equals(magic, "MYSZ", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Nieprawidłowy format pliku logu myszy.");
        }

        var version = br.ReadByte();
        if (version is not (2 or 3 or MouseLogFormat.Version))
        {
            throw new InvalidOperationException($"Nieobsługiwana wersja logu myszy: {version}.");
        }

        var frequency = br.ReadInt64();
        long qpcStart = 0;
        long? epochStartMs = null;
        if (version == 2)
        {
            _ = br.ReadInt64(); // DateTime.UtcNow.Ticks (v2 header)
        }
        else
        {
            epochStartMs = br.ReadInt64();
            qpcStart = br.ReadInt64();
        }

        var sessionGuid = new Guid(br.ReadBytes(16));
        var frames = new List<MouseFrame>();
        var anchors = new List<(long Qpc, long FileTimeUtc)>();
        long dropped = 0;
        var corruptChunks = 0;
        string? metadata = null;

        if (version < MouseLogFormat.Version)
        {
            ReadFlatFrames(br, version, frames);
            return new MouseLogContents(version, frequency, qpcStart, epochStartMs, sessionGuid, null, frames, anchors, 0, 0);
        }

        var metaLength = br.ReadInt32();
        if (metaLength > 0)
        {
            metadata = Encoding.UTF8.GetString(br.ReadBytes(metaLength));
        }

        var header = new byte[16];
        while (TryReadExactly(br, header))
        {
            var chunkMagic = BinaryPrimitives.ReadUInt32LittleEndian(header);
            var payloadBytes = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8));
            var crc = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12));
            if (chunkMagic != MouseLogFormat.ChunkMagic || payloadBytes < 0 || payloadBytes % MouseLogFormat.RecordSize != 0)
            {
                corruptChunks++;
                break;
            }

            var payload = br.ReadBytes(payloadBytes);
            if (payload.Length != payloadBytes)
            {
                corruptChunks++;
                break;
            }

            if (MouseLogFormat.Crc32(payload) != crc)
            {
                corruptChunks++;
                continue;
            }

            for (var off = 0; off < payload.Length; off += MouseLogFormat.RecordSize)
            {
                var rec = payload.AsSpan(off, MouseLogFormat.RecordSize);
                var qpc = BinaryPrimitives.ReadInt64LittleEndian(rec[8..]);
                switch (rec[0])
                {
                    case MouseLogFormat.KindMouse:
                        frames.Add(new MouseFrame(
                            Sequence: frames.Count + 1,
                            TimestampQpc: qpc,
                            EpochMs: 0,
                            DeltaX: BinaryPrimitives.ReadInt32LittleEndian(rec[16..]),
                            DeltaY: BinaryPrimitives.ReadInt32LittleEndian(rec[20..]),
                            ButtonFlags: BinaryPrimitives.ReadUInt16LittleEndian(rec[24..]),
                            ButtonData: BinaryPrimitives.ReadUInt16LittleEndian(rec[26..])));
                        break;
                    case MouseLogFormat.KindClockAnchor:
                        anchors.Add((qpc, BinaryPrimitives.ReadInt64LittleEndian(rec[16..])));
                        break;
                    case MouseLogFormat.KindOverflow:
                        dropped = Math.Max(dropped, BinaryPrimitives.ReadInt64LittleEndian(rec[16..]));
                        break;
                }
            }
        }

        if (anchors.Count > 0)
        {
            for (var i = 0; i < frames.Count; i++)
            {
                var f = frames[i];
                frames[i] = f with { EpochMs = EpochMsAt(f.TimestampQpc, anchors, frequency) };
            }
        }

        return new MouseLogContents(version, frequency, qpcStart, epochStartMs, sessionGuid, metadata, frames, anchors, dropped, corruptChunks);
    }

    /// <summary>Maps QPC to Unix ms via the nearest preceding QPC↔UTC anchor (first anchor before it).</summary>
    internal static long EpochMsAt(long qpc, IReadOnlyList<(long Qpc, long FileTimeUtc)> anchors, long frequency)
    {
        var anchor = anchors[0];
        foreach (var a in anchors)
        {
            if (a.Qpc > qpc)
            {
                break;
            }

            anchor = a;
        }

        return MouseLogFormat.FileTimeToUnixMs(anchor.FileTimeUtc) + (qpc - anchor.Qpc) * 1000L / frequency;
    }

    private static bool TryReadExactly(BinaryReader br, byte[] buffer)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = br.Read(buffer, read, buffer.Length - read);
            if (n == 0)
            {
                return false;
            }

            read += n;
        }

        return true;
    }

    private static void ReadFlatFrames(BinaryReader br, byte version, List<MouseFrame> frames)
    {
        while (true)
        {
            try
            {
                var sequence = br.ReadInt64();
                var timestampQpc = br.ReadInt64();
                var epochMs = version >= 3 ? br.ReadInt64() : 0L;
                var dx = br.ReadInt32();
                var dy = br.ReadInt32();
                var flags = br.ReadUInt16();
                var data = br.ReadUInt16();
                frames.Add(new MouseFrame(sequence, timestampQpc, epochMs, dx, dy, flags, data));
            }
            catch (EndOfStreamException)
            {
                return;
            }
        }
    }
}
