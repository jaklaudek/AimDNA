using AimDNA.Starter;
using Xunit;

namespace AimDNA.Starter.Tests;

public class SyncQualityEvaluatorTests
{
    [Fact]
    public void Evaluate_PassesWhenGatesMet()
    {
        // 5 matched residuals with small absolute error and negligible drift.
        var residuals = new List<(int Tick, double ResidualMs)>
        {
            (1000, 1.0),
            (2000, -2.0),
            (3000, 1.5),
            (4000, -1.0),
            (5000, 2.0)
        };

        var report = SyncQualityEvaluator.Evaluate(
            residuals,
            calibrationTick: 1000,
            calibrationClickQpc: 10_000,
            tick0: 1000,
            qpc0: 10_000,
            qpcPerTick: 156_250);

        Assert.True(report.SyncPassed);
        Assert.False(report.ExcludedFromRt);
        Assert.Equal(5, report.MatchedPairCount);
        Assert.Null(report.FailureReason);
    }

    [Fact]
    public void Evaluate_FailsWhenTooFewPairsOrHighDrift()
    {
        var residuals = new List<(int Tick, double ResidualMs)>
        {
            (1000, 0.0),
            (2000, 25.0),
            (3000, 40.0)
        };

        var report = SyncQualityEvaluator.Evaluate(
            residuals,
            calibrationTick: 1000,
            calibrationClickQpc: 10_000,
            tick0: 1000,
            qpc0: 10_000,
            qpcPerTick: 156_250);

        Assert.False(report.SyncPassed);
        Assert.True(report.ExcludedFromRt);
        Assert.Contains("MatchedPairs", report.FailureReason!);
        Assert.Contains("DriftMsPerMatch", report.FailureReason!);
    }

    [Fact]
    public void RobustDrift_IgnoresSingleOutlierAtEnd()
    {
        // Flat residuals with one bad last pair: |last − first| would report 24 ms; Theil–Sen stays ~0.
        var residuals = new List<(int Tick, double ResidualMs)>
        {
            (1000, 1.0), (1500, -1.0), (2000, 0.5), (2500, -0.5), (3000, 1.0), (3500, 25.0)
        };

        var drift = SyncQualityEvaluator.RobustDriftMs(residuals);

        Assert.NotNull(drift);
        Assert.True(drift < 5d, $"drift={drift}");
    }

    [Fact]
    public void RobustDrift_MeasuresLinearTrend()
    {
        var residuals = Enumerable.Range(0, 10).Select(i => (1000 + i * 100, i * 2.0)).ToList();

        Assert.Equal(18d, SyncQualityEvaluator.RobustDriftMs(residuals)!.Value, precision: 6);
    }

    [Fact]
    public void FitDriftLine_RecoversSlopeAndPpmFromACleanLinearTrend()
    {
        // 0.0005 ms/tick at 64 Hz ≈ 32 ppm, typical QPC vs server tick mismatch (the ~30 ppm case in DECISIONS.md).
        const double slopeMsPerTick = 0.0005;
        var residuals = Enumerable.Range(0, 20)
            .Select(i => (Tick: 1000 + i * 4000, ResidualMs: 3.0 + i * 4000 * slopeMsPerTick))
            .ToList();

        var fit = SyncQualityEvaluator.FitDriftLine(residuals, tickRateHz: 64d);

        Assert.NotNull(fit);
        Assert.Equal(slopeMsPerTick, fit!.Value.SlopeMsPerTick, precision: 9);
        Assert.Equal(1.0, fit.Value.InlierShare, precision: 6);
        Assert.Equal(32d, fit.Value.DriftPpm, precision: 0);
    }

    [Fact]
    public void FitDriftLine_LowInlierShareWhenPointsAreScattered()
    {
        var residuals = new List<(int Tick, double ResidualMs)>
        {
            (1000, 1.0), (2000, 30.0), (3000, -25.0), (4000, 2.0), (5000, 40.0), (6000, -1.0)
        };

        var fit = SyncQualityEvaluator.FitDriftLine(residuals, tickRateHz: 64d);

        Assert.NotNull(fit);
        Assert.True(fit!.Value.InlierShare < SyncQualityEvaluator.SlopeCorrectionMinInlierShare, $"inlierShare={fit.Value.InlierShare}");
    }

    [Fact]
    public void ShouldAttemptSlopeCorrection_TrueOnlyWhenPairsAndP95PassButDriftFails()
    {
        // Centered around the midpoint tick, like real post-offset-refinement residuals: P95 stays
        // comfortably inside the 30 ms gate while the Theil–Sen drift (slope × full span) blows past 20 ms.
        var driftOnlyFailure = SyncQualityEvaluator.Evaluate(
            Enumerable.Range(0, 20).Select(i => (Tick: 1000 + i * 4000, ResidualMs: (1000 + i * 4000 - 39000) * 0.0005)).ToList(),
            calibrationTick: 1000, calibrationClickQpc: 10_000, tick0: 1000, qpc0: 10_000, qpcPerTick: 156_250);
        Assert.True(SyncQualityEvaluator.ShouldAttemptSlopeCorrection(driftOnlyFailure));

        var tooFewPairs = SyncQualityEvaluator.Evaluate(
            new List<(int Tick, double ResidualMs)> { (1000, 0.0), (2000, 25.0), (3000, 40.0) },
            calibrationTick: 1000, calibrationClickQpc: 10_000, tick0: 1000, qpc0: 10_000, qpcPerTick: 156_250);
        Assert.False(SyncQualityEvaluator.ShouldAttemptSlopeCorrection(tooFewPairs));

        var passing = SyncQualityEvaluator.Evaluate(
            new List<(int Tick, double ResidualMs)> { (1000, 1.0), (2000, -2.0), (3000, 1.5), (4000, -1.0), (5000, 2.0) },
            calibrationTick: 1000, calibrationClickQpc: 10_000, tick0: 1000, qpc0: 10_000, qpcPerTick: 156_250);
        Assert.False(SyncQualityEvaluator.ShouldAttemptSlopeCorrection(passing));
    }
}
