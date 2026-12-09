using System.Diagnostics;
using AimDNA.Starter;
using Xunit;

namespace AimDNA.Starter.Tests;

public class MouseLogFormatTests
{
    [Fact]
    public void V4_RoundTripsSamplesAnchorsAndMetadata()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mysz-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var start = Stopwatch.GetTimestamp();
            Guid session;
            using (var writer = new MouseLogWriter(dir))
            {
                writer.StartSession("{\"DeclaredPollingHz\":1000}");
                session = writer.SessionGuid;
                for (var i = 0; i < 5000; i++)
                {
                    writer.TryWrite(new MouseSample
                    {
                        Qpc = start + i * 10_000,
                        DeltaX = i % 7 - 3,
                        DeltaY = -(i % 5),
                        ButtonFlags = i == 4000 ? RawInputInterop.RI_MOUSE_LEFT_BUTTON_DOWN : (ushort)0,
                        BatchSeq = (uint)(i / 4),
                        BatchSize = 4,
                        ReadDeltaQpc = (uint)((3 - i % 4) * 10_000)
                    });
                }

                writer.StopSession();
            }

            var log = MouseLogReader.Read(Directory.GetFiles(dir, "mouse_log_*.mll.gz").Single());

            Assert.Equal(MouseLogFormat.Version, log.Version);
            Assert.Equal(session, log.SessionGuid);
            Assert.Contains("DeclaredPollingHz", log.MetadataJson);
            Assert.Equal(5000, log.Frames.Count);
            Assert.Equal(0, log.CorruptChunks);
            Assert.Equal(0, log.DroppedSamples);
            Assert.NotEmpty(log.ClockAnchors);
            Assert.Equal(start + 4000 * 10_000, log.Frames.Single(f => f.ButtonFlags != 0).TimestampQpc);
            Assert.Equal(1 % 7 - 3, log.Frames[1].DeltaX);
            Assert.All(log.Frames, f => Assert.True(f.EpochMs > 0));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void SpscRing_RejectsWhenFullAndPreservesOrder()
    {
        var ring = new SpscRing<int>(4);
        for (var i = 0; i < 4; i++)
        {
            Assert.True(ring.TryEnqueue(i));
        }

        Assert.False(ring.TryEnqueue(99));
        for (var i = 0; i < 4; i++)
        {
            Assert.True(ring.TryDequeue(out var v));
            Assert.Equal(i, v);
        }

        Assert.False(ring.TryDequeue(out _));
    }
}
