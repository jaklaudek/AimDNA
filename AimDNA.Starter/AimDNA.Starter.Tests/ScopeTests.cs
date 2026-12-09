namespace AimDNA.Starter.Tests;

public sealed class ScopeTests
{
    private const double AwpFactor = 40d / 90d;
    private const double DegPerCount = 2.2 * 0.022;

    private static readonly MouseCvars Cvars = MouseCvars.FromMetadataJson(MatchFixture.CvarsJson)!;

    [Theory]
    [InlineData("weapon_awp", 1, 40d)]
    [InlineData("weapon_awp", 2, 10d)]
    [InlineData("awp", 2, 10d)]
    [InlineData("weapon_ssg08", 1, 40d)]
    [InlineData("weapon_ssg08", 2, 15d)]
    [InlineData("weapon_scar20", 2, 15d)]
    [InlineData("weapon_aug", 2, 45d)]
    [InlineData("weapon_sg556", 1, 55d)]
    public void Zoom_fov_follows_weapon_and_zoom_level(string weapon, int level, double expected) =>
        Assert.Equal(expected, ScopeModel.ZoomFovDeg(ScopeConfig.Default, weapon, level));

    [Fact]
    public void Unknown_weapon_has_no_scope()
    {
        Assert.Null(ScopeModel.ZoomFovDeg(ScopeConfig.Default, "weapon_ak47", 1));
        Assert.Null(ScopeModel.ZoomFovDeg(ScopeConfig.Default, null, 1));
    }

    [Fact]
    public void Sensitivity_factor_is_linear_in_fov_and_scales_with_zoom_ratio()
    {
        Assert.Equal(AwpFactor, ScopeModel.SensitivityFactor(Cvars, ScopeConfig.Default, "weapon_awp", true, 1), 9);
        Assert.Equal(10d / 90d, ScopeModel.SensitivityFactor(Cvars, ScopeConfig.Default, "weapon_awp", true, 2), 9);
        Assert.Equal(1d, ScopeModel.SensitivityFactor(Cvars, ScopeConfig.Default, "weapon_awp", false, null));
        Assert.Equal(1d, ScopeModel.SensitivityFactor(Cvars, ScopeConfig.Default, "weapon_ak47", true, 1));

        var withRatio = Cvars with { ZoomSensitivityRatio = 1.2 };
        Assert.Equal(AwpFactor * 1.2, ScopeModel.SensitivityFactor(withRatio, ScopeConfig.Default, "weapon_awp", true, 1), 9);

        var tan = new ScopeConfig { SensitivityScaling = ScopeConfig.TangentScaling };
        Assert.Equal(Math.Tan(20 * Math.PI / 180), ScopeModel.SensitivityFactor(Cvars, tan, "weapon_awp", true, 1), 9);
    }

    [Fact]
    public void Scoped_display_is_narrower_than_the_session_display()
    {
        var wide = DisplayProfile.Default;
        var scoped = ScopeModel.DisplayFor(wide, ScopeConfig.Default, "weapon_awp", true, 1);
        var zoom2 = ScopeModel.DisplayFor(wide, ScopeConfig.Default, "weapon_awp", true, 2);

        Assert.Same(wide, ScopeModel.DisplayFor(wide, ScopeConfig.Default, "weapon_awp", false, null));
        Assert.InRange(scoped.HorizontalFovDeg, 50d, 53d);
        Assert.True(zoom2.HorizontalFovDeg < scoped.HorizontalFovDeg);
    }

    private static MatchInputs ScopedMouseInputs(double yawScale, bool scopedFromStart = true)
    {
        static int Wave(int ms) => (int)Math.Round(5 * Math.Sin(ms / 80d));
        var (mouse, frames) = MatchFixture.RotatingPlayer(
            2000, Wave, yawScale: yawScale, weapon: "weapon_awp", scopedAtTick: t => scopedFromStart || t >= 1000);
        var demo = MatchFixture.Demo(frames, 2000);
        return MatchFixture.Inputs(demo, mouse.Where(m => m.DeltaX != 0).ToList());
    }

    [Fact]
    public void Mouse_samples_carry_the_scope_factor_into_view_degrees()
    {
        var inputs = ScopedMouseInputs(AwpFactor, scopedFromStart: false);

        var early = inputs.Mouse.First(m => m.TimeMs > 300 && m.Dx != 0);
        var late = inputs.Mouse.First(m => m.TimeMs > 20000 && m.Dx != 0);

        Assert.Equal(1d, early.ScopeFactor);
        Assert.Equal(-early.Dx * DegPerCount, early.DYawDeg, 9);
        Assert.Equal(AwpFactor, late.ScopeFactor, 9);
        Assert.Equal(-late.Dx * DegPerCount * AwpFactor, late.DYawDeg, 9);
    }

    [Fact]
    public void Scope_calibration_confirms_the_model_when_the_demo_follows_the_scoped_sensitivity()
    {
        var inputs = ScopedMouseInputs(AwpFactor);
        var report = ViewAngleValidation.Run(inputs, new ViewValidationConfig());

        var cal = Assert.Single(report.ScopeCalibration!);
        Assert.Equal("weapon_awp", cal.Weapon);
        Assert.Equal(1, cal.ZoomLevel);
        Assert.Equal(AwpFactor, cal.AppliedFactor, 4);
        Assert.InRange(cal.Gain!.Value, 0.98, 1.02);
        Assert.InRange(cal.MeasuredFactor!.Value, AwpFactor - 0.01, AwpFactor + 0.01);
    }

    [Fact]
    public void Scope_calibration_flags_a_demo_that_ignores_the_scope_factor()
    {
        var inputs = ScopedMouseInputs(1d);
        var cal = Assert.Single(ViewAngleValidation.Run(inputs, new ViewValidationConfig()).ScopeCalibration!);

        Assert.InRange(cal.Gain!.Value, 2.2, 2.3);
        Assert.InRange(cal.MeasuredFactor!.Value, 0.99, 1.01);
    }

    private static List<Cs2PlayerStateSample> Enemy(int endTick, double x, double y) =>
        Enumerable.Range(0, endTick / 4 + 1)
            .Select(i => MatchFixture.Frame(i * 4, 0, userId: 2, x: x, y: y, team: "T"))
            .ToList();

    private static FovOnsetResult Onsets(double enemyOffsetDeg, Func<int, bool> scopedAtTick, int endTick = 400)
    {
        var y = 1000 * Math.Tan(enemyOffsetDeg * Math.PI / 180);
        var local = Enumerable.Range(0, endTick / 4 + 1)
            .Select(i =>
            {
                var scoped = scopedAtTick(i * 4);
                return MatchFixture.Frame(
                    i * 4, 0, weapon: "weapon_awp", scoped: scoped, zoom: scoped ? 1 : null, spotted: new[] { 2 });
            })
            .ToList();
        var demo = MatchFixture.Demo(local.Concat(Enemy(endTick, 1000, y)).ToList(), endTick);
        return FovOnsetDetector.Detect(MatchFixture.Inputs(demo, Array.Empty<MouseFrame>()), new EyeHeightConfig());
    }

    [Fact]
    public void Enemy_inside_unscoped_fov_but_outside_scope_fov_has_no_onset_while_scoped()
    {
        Assert.Single(Onsets(30, _ => false).Onsets);

        var scoped = Onsets(30, _ => true);
        Assert.Empty(scoped.Onsets);
        Assert.Equal(1, scoped.Comparison.SpottedIntervalsNeverInFov);
    }

    [Fact]
    public void Enemy_inside_scope_fov_gives_a_scoped_onset_with_zoom_details()
    {
        var onset = Assert.Single(Onsets(20, _ => true).Onsets);

        Assert.True(onset.LocalScoped);
        Assert.Equal(1, onset.ZoomLevel);
        Assert.Equal(40d, onset.ZoomFovDeg);
        Assert.Equal("weapon_awp", onset.LocalWeapon);
    }

    [Fact]
    public void Unscoping_brings_an_enemy_into_view_and_opens_the_onset_at_that_moment()
    {
        var result = Onsets(30, t => t < 200);

        var onset = Assert.Single(result.Onsets);
        Assert.InRange(onset.Tick, 200, 208);
        Assert.False(onset.LocalScoped);
        Assert.Equal("fov_entry", onset.Trigger);
    }

    [Fact]
    public void Scoped_samples_are_counted_and_split_in_reaction_time_medians()
    {
        var onsets = new[]
        {
            new SpottedOnsetTimed(100, null, 1000, 2, null, true, 1),
            new SpottedOnsetTimed(500, null, 9000, 3, null, false, null)
        };
        var clicks = new[] { 1450d, 9300d };

        var result = ReactionTimeCalculator.ComputeEngagements(onsets, clicks);

        Assert.True(result.Samples[0].Scoped);
        Assert.Equal(1, result.Samples[0].ZoomLevel);
        Assert.False(result.Samples[1].Scoped);
        Assert.Equal(1, result.ScopedAcceptedCount);
        Assert.Equal(450d, result.MedianAcceptedScopedMs!.Value, 6);
        Assert.Equal(300d, result.MedianAcceptedUnscopedMs!.Value, 6);
    }

    private static MatchInputs PsychInputs(Func<int, int> dxAtMs, int endTick, bool scoped)
    {
        var (mouse, frames) = MatchFixture.RotatingPlayer(
            endTick, dxAtMs, yawScale: AwpFactor, weapon: "weapon_awp", scopedAtTick: _ => scoped);
        return MatchFixture.Inputs(MatchFixture.Demo(frames, endTick), mouse.Where(m => m.DeltaX != 0).ToList());
    }

    [Fact]
    public void Scoped_tremor_is_reported_apart_from_unscoped_windows_and_in_view_degrees()
    {
        static int Tremor(int ms) => ms % 100 is >= 10 and < 40 ? (ms % 2 == 0 ? 1 : -1) : 0;
        var open = PsychInputs(Tremor, 3000, scoped: false);
        var scoped = PsychInputs(Tremor, 3000, scoped: true);

        var jOpen = PsychomotorFeatures.Jitter(open, new ViewModel(open, TickTimeSeries.Build(open)), new JitterConfig());
        var jScoped = PsychomotorFeatures.Jitter(scoped, new ViewModel(scoped, TickTimeSeries.Build(scoped)), new JitterConfig());

        Assert.True(jOpen.StillWindows > 400);
        Assert.Equal(0, jOpen.ScopedStillWindows);
        Assert.Equal(0, jScoped.StillWindows);
        Assert.True(jScoped.ScopedStillWindows > 400);
        var ratio = jScoped.ScopedMedianDetrendedRmsDeg!.Value / jOpen.CalmMedianDetrendedRmsDeg!.Value;
        Assert.InRange(ratio, AwpFactor - 0.03, AwpFactor + 0.03);
    }

    [Fact]
    public void Scoped_flicks_are_kept_out_of_the_unscoped_flick_statistics()
    {
        static int Flick(int ms) =>
            ms is >= 1000 and < 1100 ? -(int)Math.Round(15 * Math.Sin(Math.PI * (ms - 1000) / 100d)) : 0;
        var open = PsychInputs(Flick, 200, scoped: false);
        var scoped = PsychInputs(Flick, 200, scoped: true);

        var oOpen = PsychomotorFeatures.Overshoot(open, new ViewModel(open, TickTimeSeries.Build(open)), new OvershootConfig(), new EyeHeightConfig());
        var oScoped = PsychomotorFeatures.Overshoot(scoped, new ViewModel(scoped, TickTimeSeries.Build(scoped)), new OvershootConfig(), new EyeHeightConfig());

        Assert.Equal(1, oOpen.FlickCount);
        Assert.Equal(0, oOpen.ScopedFlickCount);
        Assert.Equal(0, oScoped.FlickCount);
        Assert.Equal(1, oScoped.ScopedFlickCount);
        Assert.InRange(
            oScoped.ScopedMedianAmplitudeDeg!.Value / oOpen.MedianAmplitudeDeg!.Value, AwpFactor - 0.03, AwpFactor + 0.03);
    }
}
