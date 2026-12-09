namespace AimDNA.Starter.Tests;

public sealed class FovGeometryAndOnsetTests
{
    private static readonly DisplayProfile Wide = DisplayProfile.Default;
    private static readonly DisplayProfile Square = DisplayProfile.FromPreset(DisplayProfile.Stretched1280x960);
    private static readonly Vec3 Eye = new(0, 0, 64.09);

    private static Vec3 At(double yawDeg, double pitchDeg, double dist = 1000)
    {
        var (f, _, _) = FovGeometry.Basis(pitchDeg, yawDeg);
        return new Vec3(Eye.X + f.X * dist, Eye.Y + f.Y * dist, Eye.Z + f.Z * dist);
    }

    [Fact]
    public void Target_straight_ahead_is_centred()
    {
        var p = FovGeometry.Project(Eye, 0, 0, new Vec3(500, 0, 64.09), Wide);
        Assert.True(p.InFov);
        Assert.Equal(0d, p.AngleOffAxisDeg, 6);
        Assert.Equal(0d, p.U, 9);
        Assert.Equal(0d, p.V, 9);
    }

    [Fact]
    public void Positive_yaw_turns_left_and_positive_pitch_looks_down()
    {
        var left = FovGeometry.Project(Eye, 0, 0, new Vec3(1000, 100, 64.09), Wide);
        Assert.True(left.YawOffsetDeg < 0);
        var below = FovGeometry.Project(Eye, 0, 0, new Vec3(1000, 0, 0), Wide);
        Assert.True(below.PitchOffsetDeg < 0);
        Assert.Equal(0d, FovGeometry.Project(Eye, 0, 90, new Vec3(0, 1000, 64.09), Wide).AngleOffAxisDeg, 6);
        Assert.Equal(0d, FovGeometry.Project(Eye, 30, 0, At(0, 30), Wide).AngleOffAxisDeg, 6);
    }

    [Theory]
    [InlineData(53.0, true)]
    [InlineData(53.2, false)]
    public void Horizontal_edge_matches_16_9_fov(double offsetDeg, bool inFov)
    {
        Assert.Equal(inFov, FovGeometry.Project(Eye, 0, 0, At(-offsetDeg, 0), Wide).InFov);
    }

    [Fact]
    public void Same_target_is_outside_4_3_but_inside_16_9()
    {
        var target = At(-50, 0);
        Assert.True(FovGeometry.Project(Eye, 0, 0, target, Wide).InFov);
        Assert.False(FovGeometry.Project(Eye, 0, 0, target, Square).InFov);
    }

    [Theory]
    [InlineData(36.8, true)]
    [InlineData(37.0, false)]
    [InlineData(-36.8, true)]
    [InlineData(-37.0, false)]
    public void Vertical_edge_is_73_74_for_every_aspect(double pitchOffset, bool inFov)
    {
        var target = At(0, -pitchOffset);
        Assert.Equal(inFov, FovGeometry.Project(Eye, 0, 0, target, Wide).InFov);
        Assert.Equal(inFov, FovGeometry.Project(Eye, 0, 0, target, Square).InFov);
    }

    [Fact]
    public void Target_behind_is_never_in_fov()
    {
        var p = FovGeometry.Project(Eye, 0, 0, new Vec3(-500, 0, 64.09), Wide);
        Assert.False(p.InFov);
        Assert.Equal(180d, p.AngleOffAxisDeg, 6);
        Assert.True(double.IsPositiveInfinity(p.Margin));
    }

    [Fact]
    public void Corner_uses_view_space_not_angle_box()
    {
        // 50° left and 35° up are each inside the half-FOVs, but the combined direction falls outside the image.
        var target = At(-50, -35);
        Assert.False(FovGeometry.Project(Eye, 0, 0, target, Wide).InFov);
    }

    [Fact]
    public void Track_interpolates_between_frames_only()
    {
        var track = new PlayerTrack(new[]
        {
            MatchFixture.Frame(0, 350, userId: 2, x: 0),
            MatchFixture.Frame(4, 10, userId: 2, x: 100),
            MatchFixture.Frame(40, 10, userId: 2, x: 100)
        });
        var mid = track.At(2)!;
        Assert.Equal(50d, mid.Origin.X, 6);
        Assert.Equal(0d, Math.Abs(AngleMath.WrapDeg(mid.Yaw!.Value)), 6);
        Assert.Null(track.At(20));
        Assert.Null(track.At(41));
    }

    private static List<Cs2PlayerStateSample> Enemy(int endTick, double x, double y, int userId = 2) =>
        Enumerable.Range(0, endTick / 4 + 1)
            .Select(i => MatchFixture.Frame(i * 4, 0, userId: userId, x: x, y: y, team: "T"))
            .ToList();

    [Fact]
    public void Spotted_enemy_in_view_opens_onset_at_spotted_tick()
    {
        var local = Enumerable.Range(0, 101)
            .Select(i => MatchFixture.Frame(i * 4, 0, spotted: i * 4 >= 200 ? new[] { 2 } : null))
            .ToList();
        var demo = MatchFixture.Demo(local.Concat(Enemy(400, 1000, 0)).ToList(), 400);
        var result = FovOnsetDetector.Detect(MatchFixture.Inputs(demo, Array.Empty<MouseFrame>()), new EyeHeightConfig());

        var onset = Assert.Single(result.Onsets);
        Assert.Equal(200, onset.Tick);
        Assert.Equal("spotted", onset.Trigger);
        Assert.Equal(0d, onset.ShiftFromSpottedMs);
        Assert.Equal(1, result.Comparison.HasSpottedOnsets);
    }

    [Fact]
    public void Spotted_enemy_behind_enters_view_when_player_turns()
    {
        // Enemy straight left (+Y). Player turns left at 4 counts/ms ≈ 193.6 °/s via the mouse; the demo follows.
        var (mouse, frames) = MatchFixture.RotatingPlayer(400, ms => ms is > 1000 and <= 1400 ? -4 : 0);
        var local = frames.Select(f => f with { SpottedEnemyUserIds = new[] { 2 } }).ToList();
        var demo = MatchFixture.Demo(local.Concat(Enemy(400, 0, 1000)).ToList(), 400);
        var inputs = MatchFixture.Inputs(demo, mouse);
        var result = FovOnsetDetector.Detect(inputs, new EyeHeightConfig());

        var onset = Assert.Single(result.Onsets);
        Assert.Equal("fov_entry", onset.Trigger);
        Assert.True(onset.ShiftFromSpottedMs > 0);
        Assert.NotEqual(Math.Floor(onset.OnsetTick), onset.OnsetTick);
        // The enemy (yaw 90°) reaches the 16:9 image edge (53.13° half-FOV) at view yaw 36.87°; the view turns
        // 0.1936°/ms from 1000 ms. Row N holds mouse input mapped up to N + 1, onsets are stamped at row N.
        var expectedMs = 1000 + 36.87 / (4 * 2.2 * 0.022) - 1000 / MatchFixture.TickRate;
        Assert.InRange(onset.OnsetTimeMs - MatchFixture.QpcAtMs(0) * 1000d / MatchFixture.Freq, expectedMs - 8, expectedMs + 8);
        Assert.Equal(0, result.Comparison.SpottedIntervalsNeverInFov);
    }

    [Fact]
    public void Spotted_interval_outside_view_is_counted_and_respot_keeps_last_visible()
    {
        var local = Enumerable.Range(0, 101)
            .Select(i => MatchFixture.Frame(i * 4, 0, spotted: i * 4 is (>= 40 and < 80) or (>= 200 and < 240) or >= 260 ? new[] { 2 } : null))
            .ToList();
        var enemyFrames = Enumerable.Range(0, 101)
            .Select(i => MatchFixture.Frame(i * 4, 0, userId: 2, x: i * 4 < 100 ? -1000 : 1000, team: "T"))
            .ToList();
        var demo = MatchFixture.Demo(local.Concat(enemyFrames).ToList(), 400);
        var result = FovOnsetDetector.Detect(MatchFixture.Inputs(demo, Array.Empty<MouseFrame>()), new EyeHeightConfig());

        Assert.Equal(3, result.Comparison.HasSpottedOnsets);
        Assert.Equal(1, result.Comparison.SpottedIntervalsNeverInFov);
        Assert.Equal(2, result.Onsets.Count);
        Assert.Null(result.Onsets[0].LastVisibleTick);
        Assert.Equal(239, result.Onsets[1].LastVisibleTick);
    }

    [Fact]
    public void Dead_enemy_and_teammate_are_ignored()
    {
        var local = Enumerable.Range(0, 51).Select(i => MatchFixture.Frame(i * 4, 0, spotted: new[] { 2, 3 })).ToList();
        var dead = Enumerable.Range(0, 51).Select(i => MatchFixture.Frame(i * 4, 0, userId: 2, x: 1000, alive: false, team: "T"));
        var mate = Enumerable.Range(0, 51).Select(i => MatchFixture.Frame(i * 4, 0, userId: 3, x: 1000, team: "CT"));
        var demo = MatchFixture.Demo(local.Concat(dead).Concat(mate).ToList(), 200);
        Assert.Empty(FovOnsetDetector.Detect(MatchFixture.Inputs(demo, Array.Empty<MouseFrame>()), new EyeHeightConfig()).Onsets);
    }
}
