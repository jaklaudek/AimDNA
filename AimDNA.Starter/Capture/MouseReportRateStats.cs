namespace AimDNA.Starter;

/// <summary>
/// Per-report interval histogram summary (see <see cref="RawMouseCaptureThread.ReportIntervalSnapshot"/>):
/// bins of <see cref="BinMicros"/> µs; only gaps of continuous motion (≤ <see cref="MaxGapMicros"/>) are counted.
/// </summary>
internal sealed record MouseReportRateStats(
    string Window,
    long Intervals,
    double? MedianIntervalMs,
    double? P10IntervalMs,
    double? P90IntervalMs,
    double? MedianHz)
{
    public const int BinMicros = 50;
    public const int MaxGapMicros = 20_000;
    public const int BinCount = MaxGapMicros / BinMicros + 1;

    public static MouseReportRateStats FromHistogram(string window, long[] histogram, long[]? baseline = null)
    {
        var bins = new long[histogram.Length];
        long total = 0;
        for (var i = 0; i < bins.Length; i++)
        {
            bins[i] = Math.Max(0, histogram[i] - (baseline is not null && i < baseline.Length ? baseline[i] : 0));
            total += bins[i];
        }

        if (total == 0)
        {
            return new MouseReportRateStats(window, 0, null, null, null, null);
        }

        var median = Quantile(bins, total, 0.5);
        return new MouseReportRateStats(
            window,
            total,
            median,
            Quantile(bins, total, 0.1),
            Quantile(bins, total, 0.9),
            Math.Round(1000.0 / median, 1));
    }

    /// <summary>Bin centre in ms of the q-quantile.</summary>
    private static double Quantile(long[] bins, long total, double q)
    {
        var target = Math.Max(1, (long)Math.Ceiling(total * q));
        long cumulative = 0;
        for (var i = 0; i < bins.Length; i++)
        {
            cumulative += bins[i];
            if (cumulative >= target)
            {
                return Math.Round((i + 0.5) * BinMicros / 1000.0, 3);
            }
        }

        return Math.Round((bins.Length - 0.5) * BinMicros / 1000.0, 3);
    }
}
