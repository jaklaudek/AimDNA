using System.Text.Json;

namespace AimDNA.Starter.Tests;

public sealed class TickSeriesAndViewValidationTests
{
    private static int Wave(int ms) => (int)Math.Round(6 * Math.Sin(ms / 90d) + 3 * Math.Sin(ms / 23d));

    [Fact]
    public void Series_conserves_mouse_counts()
    {
        var (mouse, frames) = MatchFixture.RotatingPlayer(400, Wave);
        var inputs = MatchFixture.Inputs(MatchFixture.Demo(frames, 400), mouse);
        var series = TickTimeSeries.Build(inputs, 100, 300);
        var s = series.Summary;

        Assert.Equal(mouse.Count, s.MouseReportsInWindow + s.MouseReportsBeforeWindow + s.MouseReportsAfterWindow);
        Assert.Equal(series.Rows.Sum(r => (long)r.SumDx), s.SumDxInWindow);
        var expected = mouse.Where(m =>
        {
            var b = TickTimeSeries.BucketOf((m.TimestampQpc - MatchFixture.Qpc0) / MatchFixture.QpcPerTick);
            return b >= 100 && b <= 300;
        }).Sum(m => (long)m.DeltaX);
        Assert.Equal(expected, s.SumDxInWindow);
        Assert.Equal(201, s.RowCount);
    }

    [Fact]
    public void Bucket_convention_is_offset_ceil()
    {
        Assert.Equal(10, TickTimeSeries.BucketOf(10.0 + TickTimeSeries.BucketOffsetTicks));
        Assert.Equal(10, TickTimeSeries.BucketOf(9.5 + TickTimeSeries.BucketOffsetTicks));
        Assert.Equal(11, TickTimeSeries.BucketOf(10.0001 + TickTimeSeries.BucketOffsetTicks));
    }

    [Fact]
    public void Interpolation_takes_shortest_arc_and_holds_discrete_state()
    {
        var frames = new[]
        {
            MatchFixture.Frame(0, 170, x: 0, weapon: "weapon_ak47"),
            MatchFixture.Frame(4, -170, x: 40, weapon: "weapon_deagle")
        };
        var inputs = MatchFixture.Inputs(MatchFixture.Demo(frames, 4), Array.Empty<MouseFrame>());
        var row = TickTimeSeries.Build(inputs, 0, 4).At(2)!;

        Assert.Equal(180d, Math.Abs(row.Yaw!.Value), 6);
        Assert.Equal(20d, row.X!.Value, 6);
        Assert.Equal("weapon_ak47", row.ActiveWeapon);
        Assert.False(row.IsDemoFrame);
        Assert.True(TickTimeSeries.Build(inputs, 0, 4).At(4)!.IsDemoFrame);
    }

    [Fact]
    public void Wide_frame_gap_is_not_interpolated()
    {
        var frames = new[] { MatchFixture.Frame(0, 10), MatchFixture.Frame(40, 20) };
        var inputs = MatchFixture.Inputs(MatchFixture.Demo(frames, 40), Array.Empty<MouseFrame>());
        Assert.Null(TickTimeSeries.Build(inputs, 0, 40).At(20)!.Yaw);
    }

    [Fact]
    public void Mouse_yaw_is_pinned_to_demo_frames()
    {
        var (mouse, frames) = MatchFixture.RotatingPlayer(200, _ => 5);
        var inputs = MatchFixture.Inputs(MatchFixture.Demo(frames, 200), mouse);
        var series = TickTimeSeries.Build(inputs, 0, 200);
        for (var t = 4; t < 196; t += 4)
        {
            var next = frames.First(f => f.Tick == t + 4).Yaw!.Value;
            Assert.Equal(0d, AngleMath.WrapDeg(series.At(t + 3)!.MouseYaw!.Value + series.At(t + 4)!.DYawDeg - next), 6);
        }
    }

    [Fact]
    public void View_validation_passes_when_demo_follows_mouse()
    {
        var (mouse, frames) = MatchFixture.RotatingPlayer(2000, Wave);
        var report = ViewAngleValidation.Run(MatchFixture.Inputs(MatchFixture.Demo(frames, 2000), mouse), new ViewValidationConfig());

        Assert.True(report.Passed);
        Assert.True(report.Yaw.Correlation > 0.999);
        Assert.True(report.Yaw.MedianAbsErrorMovingDeg < 1e-6);
        Assert.Equal(1d, report.Yaw.Gain!.Value, 6);
        Assert.Equal(0d, report.BestLagMs);
    }

    [Fact]
    public void View_validation_fails_on_wrong_sign_and_missing_cvars()
    {
        var (mouse, frames) = MatchFixture.RotatingPlayer(2000, Wave, yawSign: -1);
        var flipped = ViewAngleValidation.Run(MatchFixture.Inputs(MatchFixture.Demo(frames, 2000), mouse), new ViewValidationConfig());
        Assert.False(flipped.Passed);
        Assert.True(flipped.Yaw.Correlation < -0.9);

        var (mouse2, frames2) = MatchFixture.RotatingPlayer(2000, Wave);
        var noCvars = ViewAngleValidation.Run(
            MatchFixture.Inputs(MatchFixture.Demo(frames2, 2000), mouse2, metadataJson: null),
            new ViewValidationConfig());
        Assert.False(noCvars.Passed);
    }

    [Fact]
    public void Frozen_view_and_round_start_intervals_are_excluded()
    {
        var (mouse, frames) = MatchFixture.RotatingPlayer(2000, _ => 4, frozenAtTick: t => t is > 800 and <= 1000);
        var demo = MatchFixture.Demo(frames, 2000, roundStarts: new[] { 0, 1500 });
        var report = ViewAngleValidation.Run(MatchFixture.Inputs(demo, mouse), new ViewValidationConfig());

        Assert.Equal(50, report.ExcludedViewFrozen);
        Assert.True(report.ExcludedRoundStart >= 3);
        Assert.True(report.Passed);
    }

    [Fact]
    public void Features_report_is_deterministic_and_flags_failed_sync()
    {
        var (mouse, frames) = MatchFixture.RotatingPlayer(1000, Wave);
        var demo = MatchFixture.Demo(frames, 1000);
        string Run(bool sync) => JsonSerializer.Serialize(
            FeaturesPipeline.Compute(MatchFixture.Inputs(demo, mouse, syncPassed: sync), FeatureConfig.Default, null, null),
            FeaturesPipeline.JsonOptions);

        Assert.Equal(Run(true), Run(true));
        var failed = FeaturesPipeline.Compute(MatchFixture.Inputs(demo, mouse, syncPassed: false), FeatureConfig.Default, null, null);
        Assert.Contains("sync_failed_mouse_features_null", failed.QualityFlags);
        Assert.Null(failed.ViewValidation);
    }
}
