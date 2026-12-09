namespace AimDNA.Starter;

/// <summary>
/// Sync quality gates for RT corpus (DECISIONS 2026-10-12):
/// ≥5 matched pairs; median |residual| ≤ 8 ms; P95 |residual| ≤ 30 ms; drift ≤ 20 ms/match.
/// Fail → SyncPassed=false, exclude from RT (still emit report).
/// </summary>
internal static class SyncQualityEvaluator
{
    public const int MinMatchedPairs = 5;
    public const double MedianAbsResidualMaxMs = 8d;
    public const double P95AbsResidualMaxMs = 30d;
    public const double DriftMaxMsPerMatch = 20d;

    /// <summary>Points within this of the fitted Theil–Sen line count as "on the line" for <see cref="FitDriftLine"/>.</summary>
    public const double DriftFitInlierMaxMs = 10d;

    /// <summary>Minimum inlier share required before <see cref="Cs2FusionService"/> trusts a slope correction.</summary>
    public const double SlopeCorrectionMinInlierShare = 0.8d;

    public static SyncQualityReport Evaluate(
        IReadOnlyList<(int Tick, double ResidualMs)> matchedResidualsOrdered,
        int calibrationTick,
        long calibrationClickQpc,
        int tick0,
        long qpc0,
        double qpcPerTick,
        string? calibrationWeapon = null,
        double? offsetRefinementMs = null,
        double? anchorOnlyMedianAbsResidualMs = null,
        double tickRateHz = 64d,
        double? slopeCorrectionAppliedPpm = null)
    {
        var n = matchedResidualsOrdered.Count;
        var absResiduals = matchedResidualsOrdered.Select(x => Math.Abs(x.ResidualMs)).OrderBy(x => x).ToList();
        double? medianAbs = absResiduals.Count == 0 ? null : Percentile(absResiduals, 0.50);
        double? p95Abs = absResiduals.Count == 0 ? null : Percentile(absResiduals, 0.95);
        var driftMs = RobustDriftMs(matchedResidualsOrdered);
        var driftFit = FitDriftLine(matchedResidualsOrdered, tickRateHz);

        var failures = new List<string>();
        if (n < MinMatchedPairs)
        {
            failures.Add($"MatchedPairs={n} < {MinMatchedPairs}");
        }

        if (medianAbs is null || medianAbs > MedianAbsResidualMaxMs)
        {
            failures.Add($"MedianAbsResidualMs={medianAbs?.ToString("F2") ?? "n/a"} > {MedianAbsResidualMaxMs}");
        }

        if (p95Abs is null || p95Abs > P95AbsResidualMaxMs)
        {
            failures.Add($"P95AbsResidualMs={p95Abs?.ToString("F2") ?? "n/a"} > {P95AbsResidualMaxMs}");
        }

        if (driftMs is null || driftMs > DriftMaxMsPerMatch)
        {
            failures.Add($"DriftMsPerMatch={driftMs?.ToString("F2") ?? "n/a"} > {DriftMaxMsPerMatch}");
        }

        var passed = failures.Count == 0;
        return new SyncQualityReport(
            SyncPassed: passed,
            ExcludedFromRt: !passed,
            MatchedPairCount: n,
            MedianAbsResidualMs: medianAbs,
            P95AbsResidualMs: p95Abs,
            DriftMsPerMatch: driftMs,
            CalibrationTick: calibrationTick,
            CalibrationClickQpc: calibrationClickQpc,
            Tick0: tick0,
            Qpc0: qpc0,
            QpcPerTick: qpcPerTick,
            MinMatchedPairsRequired: MinMatchedPairs,
            MedianAbsResidualMaxMs: MedianAbsResidualMaxMs,
            P95AbsResidualMaxMs: P95AbsResidualMaxMs,
            DriftMaxMsPerMatch: DriftMaxMsPerMatch,
            FailureReason: passed ? null : string.Join("; ", failures),
            CalibrationWeapon: calibrationWeapon,
            OffsetRefinementMs: offsetRefinementMs,
            AnchorOnlyMedianAbsResidualMs: anchorOnlyMedianAbsResidualMs,
            DriftPpm: driftFit?.DriftPpm,
            DriftFitInlierShare: driftFit?.InlierShare,
            SlopeCorrectionAppliedPpm: slopeCorrectionAppliedPpm);
    }

    /// <summary>
    /// True when the match failed on drift/median alone — enough clean pairs (≥ <see cref="MinMatchedPairs"/>)
    /// and a passing P95, just a tick→QPC slope that looks off. A candidate for the slope-correction retry
    /// in <see cref="Cs2FusionService"/>, instead of a flat exclusion from RT.
    /// </summary>
    public static bool ShouldAttemptSlopeCorrection(SyncQualityReport report)
    {
        if (report.SyncPassed)
        {
            return false;
        }

        return report.MatchedPairCount >= MinMatchedPairs
            && report.P95AbsResidualMs is { } p95 && p95 <= P95AbsResidualMaxMs
            && report.DriftMsPerMatch is { } drift && drift > DriftMaxMsPerMatch;
    }

    /// <summary>
    /// Theil–Sen line (slope + intercept) through tick→residual points, the share of points that actually
    /// sit close to that line, and the implied tick-clock rate mismatch in parts-per-million. A high inlier
    /// share means the residual trend looks like a genuine, linear clock-rate mismatch between the local
    /// PC's QPC and the demo tick clock (fit for a slope correction) rather than scattered/mismatched pairs,
    /// which a slope correction must not paper over.
    /// </summary>
    public static DriftLineFit? FitDriftLine(IReadOnlyList<(int Tick, double ResidualMs)> points, double tickRateHz)
    {
        if (points.Count < 2)
        {
            return null;
        }

        var slopes = new List<double>();
        for (var i = 0; i < points.Count; i++)
        {
            for (var j = i + 1; j < points.Count; j++)
            {
                var dt = points[j].Tick - points[i].Tick;
                if (dt != 0)
                {
                    slopes.Add((points[j].ResidualMs - points[i].ResidualMs) / dt);
                }
            }
        }

        if (slopes.Count == 0)
        {
            return null;
        }

        slopes.Sort();
        var slope = Percentile(slopes, 0.50);
        var intercepts = points.Select(p => p.ResidualMs - slope * p.Tick).OrderBy(x => x).ToList();
        var intercept = Percentile(intercepts, 0.50);

        var inlierCount = points.Count(p => Math.Abs(p.ResidualMs - (intercept + slope * p.Tick)) <= DriftFitInlierMaxMs);
        var inlierShare = (double)inlierCount / points.Count;

        var nominalTickDurationMs = tickRateHz > 0 ? 1000d / tickRateHz : 0d;
        var driftPpm = nominalTickDurationMs > 0 ? slope / nominalTickDurationMs * 1_000_000d : 0d;

        return new DriftLineFit(slope, intercept, inlierShare, driftPpm);
    }

    /// <summary>
    /// Drift over the match = |Theil–Sen slope of residual vs tick| × matched tick span.
    /// Robust to a single bad pair at either end, unlike |residual_last − residual_first|.
    /// </summary>
    internal static double? RobustDriftMs(IReadOnlyList<(int Tick, double ResidualMs)> points)
    {
        if (points.Count == 0)
        {
            return null;
        }

        var slopes = new List<double>();
        for (var i = 0; i < points.Count; i++)
        {
            for (var j = i + 1; j < points.Count; j++)
            {
                var dt = points[j].Tick - points[i].Tick;
                if (dt != 0)
                {
                    slopes.Add((points[j].ResidualMs - points[i].ResidualMs) / dt);
                }
            }
        }

        if (slopes.Count == 0)
        {
            return 0d;
        }

        slopes.Sort();
        var slope = Percentile(slopes, 0.50);
        var span = points.Max(p => p.Tick) - points.Min(p => p.Tick);
        return Math.Abs(slope * span);
    }

    private static double Percentile(IReadOnlyList<double> sortedAscending, double p)
    {
        if (sortedAscending.Count == 0)
        {
            return double.NaN;
        }

        if (sortedAscending.Count == 1)
        {
            return sortedAscending[0];
        }

        var idx = p * (sortedAscending.Count - 1);
        var lo = (int)Math.Floor(idx);
        var hi = (int)Math.Ceiling(idx);
        if (lo == hi)
        {
            return sortedAscending[lo];
        }

        var w = idx - lo;
        return sortedAscending[lo] * (1 - w) + sortedAscending[hi] * w;
    }
}

internal sealed record SyncQualityReport(
    bool SyncPassed,
    bool ExcludedFromRt,
    int MatchedPairCount,
    double? MedianAbsResidualMs,
    double? P95AbsResidualMs,
    double? DriftMsPerMatch,
    int CalibrationTick,
    long CalibrationClickQpc,
    int Tick0,
    long Qpc0,
    double QpcPerTick,
    int MinMatchedPairsRequired,
    double MedianAbsResidualMaxMs,
    double P95AbsResidualMaxMs,
    double DriftMaxMsPerMatch,
    string? FailureReason,
    string? CalibrationWeapon = null,
    double? OffsetRefinementMs = null,
    double? AnchorOnlyMedianAbsResidualMs = null,
    double? DriftPpm = null,
    double? DriftFitInlierShare = null,
    double? SlopeCorrectionAppliedPpm = null,
    IReadOnlyList<SyncResidualPoint>? MatchedResidualPoints = null);

/// <summary>Robust tick→residual line fit; see <see cref="SyncQualityEvaluator.FitDriftLine"/>.</summary>
internal readonly record struct DriftLineFit(double SlopeMsPerTick, double InterceptMs, double InlierShare, double DriftPpm);

/// <summary>
/// One matched gun-click pair on the tick↔residual axis, persisted verbatim in every match's features
/// JSON (a few KB) so drift can be investigated after the .dem and mouse log are gone (DECISIONS.md 2026-11-18).
/// </summary>
internal sealed record SyncResidualPoint(int Tick, double ResidualMs);
