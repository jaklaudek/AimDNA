namespace AimDNA.Starter.Tests;

public sealed class PsychomotorFeaturesTests
{
    private const double DegPerCount = 2.2 * 0.022;

    private static MouseAngleSample S(double ms, int dx, int dy = 0) =>
        new(0, 0, ms, dx, dy, 0, -dx * DegPerCount, dy * DegPerCount);

    [Fact]
    public void Detrended_rms_is_zero_for_linear_motion_and_matches_sine()
    {
        var line = Enumerable.Range(0, 100).Select(i => S(i, 2)).ToList();
        Assert.Equal(0d, PsychomotorFeatures.DetrendedRms(line, 0), 9);

        // Cumulative yaw = A·sin(2π·t/50 ms) over two full periods → RMS ≈ A/√2.
        const double amp = 1.0;
        var prev = 0d;
        var sine = new List<MouseAngleSample>();
        for (var i = 1; i <= 100; i++)
        {
            var pos = amp * Math.Sin(2 * Math.PI * i / 50d);
            sine.Add(new MouseAngleSample(0, 0, i, 0, 0, 0, pos - prev, 0));
            prev = pos;
        }

        Assert.Equal(amp / Math.Sqrt(2), PsychomotorFeatures.DetrendedRms(sine, 0), 1);
    }

    [Fact]
    public void Reversals_count_sign_changes_per_axis()
    {
        var w = new[] { S(0, 1, 1), S(1, -1, 0), S(2, 0, 1), S(3, 1, -1), S(4, 1, -1) };
        Assert.Equal(2 + 1, PsychomotorFeatures.Reversals(w));
    }

    private static MatchInputs Inputs(Func<int, int> dxAtMs, int endTick, IReadOnlyList<Cs2CombatEvent>? combat = null,
        Func<IReadOnlyList<Cs2PlayerStateSample>, IEnumerable<Cs2PlayerStateSample>>? extra = null)
    {
        var (mouse, frames) = MatchFixture.RotatingPlayer(endTick, dxAtMs);
        var samples = frames.Concat(extra?.Invoke(frames) ?? Array.Empty<Cs2PlayerStateSample>()).ToList();
        return MatchFixture.Inputs(MatchFixture.Demo(samples, endTick, combat: combat), mouse.Where(m => m.DeltaX != 0).ToList());
    }

    private static ViewModel View(MatchInputs inputs) => new(inputs, TickTimeSeries.Build(inputs));

    [Fact]
    public void Jitter_splits_calm_and_stress_windows()
    {
        // 30 alternating ±1-count reports at the start of every 100 ms window: still aiming with tremor.
        static int Tremor(int ms) => ms % 100 is >= 10 and < 40 ? (ms % 2 == 0 ? 1 : -1) : 0;
        var hurt = new Cs2CombatEvent("player_hurt", 640, "bot", null, "p1", null, 0, 20, "weapon_ak47", 2, MatchFixture.LocalUserId);
        var inputs = Inputs(Tremor, 3000, new[] { hurt });
        var j = PsychomotorFeatures.Jitter(inputs, View(inputs), new JitterConfig());

        Assert.True(j.StillWindows > 400);
        Assert.InRange(j.StressWindows, 19, 22);
        Assert.Equal(30d, j.MedianReportsPerStillWindow);
        Assert.Equal(290d, j.CalmMedianReversalsPerSecond!.Value, 0);
        Assert.InRange(j.CalmMedianDetrendedRmsDeg!.Value, 0.01, 0.05);
        Assert.Equal(1d, j.StressToCalmRmsRatio!.Value, 2);
    }

    [Fact]
    public void Jitter_needs_enough_reports_per_window()
    {
        static int Sparse(int ms) => ms % 8 == 0 ? (ms % 16 == 0 ? 1 : -1) : 0;
        var inputs = Inputs(Sparse, 1000);
        var j = PsychomotorFeatures.Jitter(inputs, View(inputs), new JitterConfig());
        Assert.Equal(0, j.StillWindows);
        Assert.Contains("report rate", j.Note);
    }

    /// <summary>Half-sine flick left (yaw +) from 1000 ms, 100 ms long, peak 6 counts/ms ≈ 290 °/s.</summary>
    private static int Flick(int ms) =>
        ms is >= 1000 and < 1100 ? -(int)Math.Round(6 * Math.Sin(Math.PI * (ms - 1000) / 100d)) : 0;

    [Fact]
    public void Flick_with_quick_reversal_is_a_micro_correction()
    {
        static int WithCorrection(int ms) => ms is >= 1105 and < 1115 ? 1 : Flick(ms);
        var inputs = Inputs(WithCorrection, 200);
        var o = PsychomotorFeatures.Overshoot(inputs, View(inputs), new OvershootConfig(), new EyeHeightConfig());

        var flick = Assert.Single(o.Flicks);
        Assert.InRange(flick.PeakSpeedDegPerSecond, 230, 300);
        Assert.InRange(flick.AmplitudeDeg, 17, 19.5);
        Assert.True(flick.MicroCorrection);
        Assert.InRange(flick.CorrectionAmplitudeDeg!.Value, 0.4, 0.55);
        Assert.InRange(flick.CorrectionTimeMs!.Value, 10, 30);
        Assert.Equal(1d, o.MicroCorrectionRate);
    }

    [Fact]
    public void Flick_without_reversal_or_late_reversal_is_not_corrected()
    {
        var clean = Inputs(Flick, 200);
        Assert.False(Assert.Single(PsychomotorFeatures.Overshoot(clean, View(clean), new OvershootConfig(), new EyeHeightConfig()).Flicks).MicroCorrection);

        static int Late(int ms) => ms is >= 1160 and < 1170 ? 1 : Flick(ms);
        var late = Inputs(Late, 200);
        Assert.False(Assert.Single(PsychomotorFeatures.Overshoot(late, View(late), new OvershootConfig(), new EyeHeightConfig()).Flicks).MicroCorrection);
    }

    [Fact]
    public void Slow_motion_and_noise_produce_no_flicks()
    {
        static int Slow(int ms) => ms % 3 == 0 ? -1 : 0;
        var inputs = Inputs(Slow, 400);
        Assert.Empty(PsychomotorFeatures.Overshoot(inputs, View(inputs), new OvershootConfig(), new EyeHeightConfig()).Flicks);
    }

    [Fact]
    public void Flick_past_a_visible_enemy_reports_target_overshoot()
    {
        var total = Enumerable.Range(1, 1200).Sum(ms => -Flick(ms) * DegPerCount);
        var targetYaw = (total - 1.0) * Math.PI / 180;
        IEnumerable<Cs2PlayerStateSample> Enemy(IReadOnlyList<Cs2PlayerStateSample> local) =>
            local.Select(f => MatchFixture.Frame(f.Tick!.Value, 0, userId: 2, x: 1000 * Math.Cos(targetYaw), y: 1000 * Math.Sin(targetYaw), team: "T"));
        var inputs = Inputs(Flick, 200, extra: Enemy);
        var spotted = inputs.LocalFrames.Select(f => f with { SpottedEnemyUserIds = new[] { 2 } }).ToList();
        var demo = MatchFixture.Demo(spotted.Concat(inputs.FramesByUserId[2]).ToList(), 200);
        var withSpot = MatchFixture.Inputs(demo, inputs.Mouse.Select(m => MatchFixture.Report(m.TimeMs - 100, m.Dx)).ToList());
        var o = PsychomotorFeatures.Overshoot(withSpot, View(withSpot), new OvershootConfig(), new EyeHeightConfig());

        var flick = Assert.Single(o.Flicks);
        Assert.Equal(2, flick.TargetUserId);
        Assert.InRange(flick.TargetOvershootDeg!.Value, 0.5, 1.05);
        Assert.Equal(1, o.AimedOvershootCount);
    }
}
