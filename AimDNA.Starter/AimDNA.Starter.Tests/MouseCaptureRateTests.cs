using System.Diagnostics;
using AimDNA.Starter;
using Xunit;

namespace AimDNA.Starter.Tests;

public class MouseCaptureRateTests
{
    private static int Bin(double ms) => (int)(ms * 1000 / MouseReportRateStats.BinMicros);

    [Fact]
    public void Stats_MedianOfOneKilohertzIntervals()
    {
        var hist = new long[MouseReportRateStats.BinCount];
        hist[Bin(0.98)] = 450;
        hist[Bin(1.0)] = 400;
        hist[Bin(8.0)] = 150;

        var stats = MouseReportRateStats.FromHistogram("w", hist);

        Assert.Equal(1000, stats.Intervals);
        Assert.Equal(1.025, stats.MedianIntervalMs);
        Assert.InRange(stats.MedianHz!.Value, 950, 1000);
        Assert.Equal(8.025, stats.P90IntervalMs!.Value, 3);
    }

    [Fact]
    public void Stats_SubtractsBaselineToIsolateSession()
    {
        var baseline = new long[MouseReportRateStats.BinCount];
        baseline[Bin(8.0)] = 1000;
        var current = (long[])baseline.Clone();
        current[Bin(1.0)] = 300;

        var stats = MouseReportRateStats.FromHistogram("session", current, baseline);

        Assert.Equal(300, stats.Intervals);
        Assert.Equal(1.025, stats.MedianIntervalMs);
    }

    [Fact]
    public void Stats_EmptyHistogramHasNoRate()
    {
        var stats = MouseReportRateStats.FromHistogram("w", new long[MouseReportRateStats.BinCount]);
        Assert.Equal(0, stats.Intervals);
        Assert.Null(stats.MedianHz);
    }

    [Theory]
    [InlineData(null, "RawInputUnthrottled")]
    [InlineData("", "RawInputUnthrottled")]
    [InlineData("rawinput", "RawInput")]
    [InlineData("RawInputUnthrottled", "RawInputUnthrottled")]
    [InlineData("bogus", "RawInputUnthrottled")]
    public void CaptureMode_Normalizes(string? raw, string expected)
    {
        Assert.Equal(expected, MouseCaptureModes.Normalize(raw));
    }

    [Fact]
    public void Writer_DeferredMetadataFactoryRunsAtHeaderWriteAndKeepsAllSamples()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mysz-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var calls = 0;
            var start = Stopwatch.GetTimestamp();
            using (var writer = new MouseLogWriter(dir))
            {
                writer.StartSession(() => $"{{\"MeasuredReportRate\":{{\"Calls\":{++calls}}}}}", headerDelayMs: 60_000);
                for (var i = 0; i < 3000; i++)
                {
                    writer.TryWrite(new MouseSample { Qpc = start + i * 10_000, DeltaX = 1 });
                }

                Thread.Sleep(100);
                Assert.Empty(Directory.GetFiles(dir, "mouse_log_*.mll.gz"));
                Assert.Equal(0, calls);
                writer.StopSession();
            }

            var log = MouseLogReader.Read(Directory.GetFiles(dir, "mouse_log_*.mll.gz").Single());
            Assert.Equal(1, calls);
            Assert.Contains("MeasuredReportRate", log.MetadataJson);
            Assert.Equal(3000, log.Frames.Count);
            Assert.Equal(0, log.CorruptChunks);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
