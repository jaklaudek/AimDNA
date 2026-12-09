namespace AimDNA.Starter.Tests;

/// <summary>Backlog 1 (spray / recoil) and 2 (crosshair placement quality) on synthetic dem+log pairs.</summary>
public sealed class AnalysisSprayAndPlacementTests
{
    private const double DegPerCount = 2.2 * 0.022; // MatchFixture cvars: sensitivity 2.2, m_yaw = m_pitch = 0.022
    private static readonly AnalysisConfig Config = new();

    /// <summary>Shot ticks of a 10-bullet AK spray (100 ms cycle at 64 tick) starting at <paramref name="startTick"/>.</summary>
    private static int[] SprayTicks(int startTick, int bullets = 10) =>
        Enumerable.Range(0, bullets).Select(k => startTick + (int)Math.Round(k * 6.4)).ToArray();

    private static Cs2WeaponFireEvent Fire(int tick, string weapon = "weapon_ak47") =>
        new(tick, "p1", null, weapon, UserId: MatchFixture.LocalUserId);

    private static double MsOfTick(int tick) => tick * 1000d / MatchFixture.TickRate;

    /// <summary>
    /// Mouse that follows <paramref name="scale"/> × the built-in AK pattern: before bullet k the cumulative pull-down is
    /// scale × Up[k] and the cumulative turn left is scale × Right[k] (one report 3 ms before each shot).
    /// </summary>
    private static List<MouseFrame> FollowPattern(IEnumerable<int[]> sprays, double scale)
    {
        var ak = RecoilPatternLibrary.BuiltIn.Get("weapon_ak47")!;
        var mouse = new List<MouseFrame>();
        foreach (var ticks in sprays)
        {
            int doneY = 0, doneX = 0;
            for (var k = 1; k < ticks.Length; k++)
            {
                var targetY = (int)Math.Round(scale * ak.Up[k] / DegPerCount);
                var targetX = (int)Math.Round(-scale * ak.Right[k] / DegPerCount); // yaw grows left: DYaw = −dx·deg
                mouse.Add(MatchFixture.Report(MsOfTick(ticks[k]) - 3, targetX - doneX, targetY - doneY));
                doneY = targetY;
                doneX = targetX;
            }
        }

        return mouse;
    }

    private static MatchInputs SprayInputs(IReadOnlyList<int[]> sprays, List<MouseFrame> mouse, IReadOnlyList<Cs2CombatEvent>? combat = null)
    {
        var end = sprays[^1][^1] + 200;
        var frames = Enumerable.Range(0, end / 4 + 1).Select(i => MatchFixture.Frame(i * 4, 0)).ToList();
        var fires = sprays.SelectMany(s => s).Select(t => Fire(t)).ToList();
        var demo = MatchFixture.Demo(frames, end, fires: fires, combat: combat);
        return MatchFixture.Inputs(demo, mouse);
    }

    private static readonly int[][] ThreeSprays = { SprayTicks(640), SprayTicks(1280), SprayTicks(1920) };

    [Fact]
    public void Perfect_pattern_compensation_gives_ratio_one_and_ok_verdict()
    {
        var inputs = SprayInputs(ThreeSprays, FollowPattern(ThreeSprays, 1d));
        var s = SprayAnalyzer.Compute(inputs, Config, RecoilPatternLibrary.BuiltIn);

        Assert.Equal(3, s.Sprays);
        Assert.Equal(3, s.SpraysWithPattern);
        Assert.InRange(s.MedianVerticalCompensationRatio!.Value, 0.97, 1.03);
        Assert.InRange(s.MedianErrorDeg!.Value, 0, 0.05);
        Assert.Equal(SprayAnalyzer.VerdictOk, s.Verdict);
        var ak = Assert.Single(s.ByWeapon);
        Assert.Equal("weapon_ak47", ak.Weapon);
        Assert.Equal(10d, ak.MedianShots);
        Assert.Equal(10, ak.Bullets.Count);
        Assert.InRange(ak.ConsistencyDeg!.Value, 0, 0.01); // identical sprays → no spread between them
        Assert.Empty(s.Insights);
    }

    [Fact]
    public void Still_mouse_is_under_compensation_and_double_pull_is_over()
    {
        var still = SprayAnalyzer.Compute(SprayInputs(ThreeSprays, new List<MouseFrame>()), Config, RecoilPatternLibrary.BuiltIn);
        Assert.Equal(0d, still.MedianVerticalCompensationRatio);
        Assert.Equal(SprayAnalyzer.VerdictUnder, still.Verdict);
        Assert.Contains(still.Insights, i => i.Id == "spray-under");
        // Without compensation bullet 10's residual equals the pattern climb.
        var b10 = still.ByWeapon[0].Bullets[9];
        Assert.Equal(b10.PatternUpDeg, b10.MedianResidualUpDeg);

        var twice = SprayAnalyzer.Compute(SprayInputs(ThreeSprays, FollowPattern(ThreeSprays, 2d)), Config, RecoilPatternLibrary.BuiltIn);
        Assert.InRange(twice.MedianVerticalCompensationRatio!.Value, 1.95, 2.05);
        Assert.Equal(SprayAnalyzer.VerdictOver, twice.Verdict);
    }

    [Fact]
    public void Hits_are_counted_per_bullet_number()
    {
        var sprays = Enumerable.Range(0, 5).Select(i => SprayTicks(640 + i * 640)).ToArray();
        // Every spray hits with bullets 1–3 only.
        var hurts = sprays.SelectMany(s => s.Take(3))
            .Select(t => new Cs2CombatEvent("player_hurt", t, "p1", null, "p2", null, 2, 27, "weapon_ak47", MatchFixture.LocalUserId, 2))
            .ToList();
        var s = SprayAnalyzer.Compute(SprayInputs(sprays, FollowPattern(sprays, 1d), hurts), Config, RecoilPatternLibrary.BuiltIn);

        Assert.Equal(1d, s.HitRateFirst3);
        Assert.Equal(0d, s.HitRateAfter3);
        var bullets = s.ByWeapon[0].Bullets;
        Assert.Equal(new[] { 5, 5, 5, 0 }, bullets.Take(4).Select(b => b.Hits));
        Assert.All(s.SprayList, r => Assert.Equal(3, r.BulletsHit));
        Assert.Contains(s.Insights, i => i.Id == "spray-falloff");
    }

    [Fact]
    public void Sprays_split_on_weapon_change_and_long_gaps_and_ignore_semi_auto()
    {
        var shots = new List<Cs2WeaponFireEvent>();
        shots.AddRange(SprayTicks(100, 5).Select(t => Fire(t)));                    // AK spray (5)
        shots.AddRange(SprayTicks(140, 4).Select(t => Fire(t, "weapon_m4a1")));     // weapon change → new spray (4)
        shots.AddRange(SprayTicks(300, 3).Select(t => Fire(t)));                    // too short
        shots.AddRange(SprayTicks(400, 6).Select(t => Fire(t, "weapon_deagle")));   // not automatic
        var frames = Enumerable.Range(0, 200).Select(i => MatchFixture.Frame(i * 4, 0)).ToList();
        var inputs = MatchFixture.Inputs(MatchFixture.Demo(frames, 800, fires: shots), new List<MouseFrame>());

        var groups = SprayAnalyzer.GroupSprays(shots, inputs, Config);

        Assert.Equal(new[] { 5, 4 }, groups.Select(g => g.Count));
        Assert.Equal("weapon_m4a1", groups[1][0].Weapon);
    }

    [Fact]
    public void Pattern_json_overrides_one_weapon_and_keeps_the_rest()
    {
        var lib = RecoilPatternLibrary.FromJson("{\"ak47\":{\"Up\":[0,1,2],\"Right\":[0,0,0]}}", "test.json");
        Assert.Equal(new[] { 0d, 1d, 2d }, lib.Get("weapon_ak47")!.Up);
        Assert.Equal("test.json", lib.Get("ak47")!.Source);
        Assert.Equal(RecoilPatternLibrary.BuiltInSource, lib.Get("weapon_m4a1_silencer")!.Source);
        Assert.Null(lib.Get("weapon_mp9"));
        Assert.True(RecoilPatternLibrary.IsAutomatic("weapon_mp9"));
        Assert.False(RecoilPatternLibrary.IsAutomatic("weapon_awp"));
    }

    // ---------------- Crosshair placement ----------------

    private static PlacementPoint Point(double yaw, double pitch, double dist = 800, string outcome = "none", string side = "T") =>
        new(0, 1, 2, side, "weapon_ak47", false, dist, CrosshairPlacementAnalyzer.DistanceBand(dist, Config),
            Math.Sqrt(yaw * yaw + pitch * pitch), yaw, pitch, outcome);

    [Fact]
    public void Score_is_100_at_one_degree_and_0_at_twenty()
    {
        Assert.Equal(100d, CrosshairPlacementAnalyzer.ScoreFor(0.5));
        Assert.Equal(100d, CrosshairPlacementAnalyzer.ScoreFor(1));
        Assert.Equal(0d, CrosshairPlacementAnalyzer.ScoreFor(20), 6);
        Assert.Equal(0d, CrosshairPlacementAnalyzer.ScoreFor(45));
        Assert.Equal(46.3, CrosshairPlacementAnalyzer.ScoreFor(5), 1);
    }

    [Fact]
    public void Heads_above_the_crosshair_are_a_too_low_bias()
    {
        var pts = Enumerable.Range(0, 10).Select(i => Point(i % 2 == 0 ? 1 : -1, 3)).ToList();
        var a = CrosshairPlacementAnalyzer.Summarize(pts, Config);

        Assert.Equal(CrosshairPlacementAnalyzer.BiasTooLow, a.VerticalBias);
        Assert.Equal(3d, a.MedianPitchOffsetDeg);
        Assert.Equal(1d, a.ShareHeadAboveCrosshair);
        Assert.Equal(1d, a.MedianAbsYawDeg);
        Assert.Contains(a.Insights, i => i.Id == "placement-too-low");

        var level = CrosshairPlacementAnalyzer.Summarize(pts.Select(p => p with { PitchOffsetDeg = 0.2 }).ToList(), Config);
        Assert.Equal(CrosshairPlacementAnalyzer.BiasOk, level.VerticalBias);

        var few = CrosshairPlacementAnalyzer.Summarize(pts.Take(3).ToList(), Config);
        Assert.Equal(CrosshairPlacementAnalyzer.NoData, few.VerticalBias);
        Assert.Empty(few.Insights);
    }

    [Fact]
    public void Breakdowns_by_distance_and_duel_win_rate_by_placement()
    {
        var pts = new List<PlacementPoint>
        {
            Point(1, 0, 300, "won"), Point(2, 0, 400, "won"), Point(1, 1, 500, "won"), Point(0, 1, 1000, "lost"),
            Point(10, 2, 1000, "lost"), Point(12, 0, 2000, "lost"), Point(9, 0, 2500, "won"), Point(20, 5, 2500, "lost"),
        };
        var a = CrosshairPlacementAnalyzer.Summarize(pts, Config);

        Assert.Equal(new[] { "close", "mid", "far" }, a.ByDistance.Select(b => b.Key));
        Assert.Equal(new[] { 3, 2, 3 }, a.ByDistance.Select(b => b.Engagements));
        Assert.Equal(0.75, a.DuelWinRateWithin5Deg);   // ≤ 5°: 3 won, 1 lost
        Assert.Equal(0.25, a.DuelWinRateOver5Deg);     // > 5°: 1 won, 3 lost
        Assert.Contains(a.Insights, i => i.Id == "placement-pays-off");
        Assert.Equal(0.5, a.ShareWithin5Deg);
        Assert.Single(a.BySide);
        Assert.Equal("rifle", Assert.Single(a.ByWeaponClass).Key);
    }

    [Fact]
    public void Placement_outcome_comes_from_kills_and_deaths_after_the_onset()
    {
        var frames = Enumerable.Range(0, 300).Select(i => MatchFixture.Frame(i * 4, 0, team: "Terrorist")).ToList();
        var combat = new[]
        {
            new Cs2CombatEvent("player_death", 700, "p1", null, "p2", null, 1, 100, "weapon_ak47", MatchFixture.LocalUserId, 2),
            new Cs2CombatEvent("player_death", 1000, "p3", null, "p1", null, 1, 100, "weapon_ak47", 3, MatchFixture.LocalUserId),
        };
        var inputs = MatchFixture.Inputs(MatchFixture.Demo(frames, 1200, combat: combat), new List<MouseFrame>());
        FovOnset Onset(int tick, int enemy, double yaw, double pitch) =>
            new(tick, tick, inputs.Sync.MsAtTick(tick), enemy, null, $"p{enemy}", 1, "spotted", tick, 0, null, false, "weapon_ak47",
                700, Math.Sqrt(yaw * yaw + pitch * pitch), yaw, pitch, 0, 0);

        var a = CrosshairPlacementAnalyzer.Compute(inputs, new[] { Onset(650, 2, 1, 0.5), Onset(950, 3, 8, 4), Onset(1100, 4, 2, 0) }, Config);

        Assert.Equal(new[] { "won", "lost", "none" }, a.Points.Select(p => p.Outcome));
        Assert.All(a.Points, p => Assert.Equal("T", p.Side));
        Assert.Equal("mid", a.Points[0].DistanceBand);
    }
}
