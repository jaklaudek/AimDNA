namespace AimDNA.Starter.Tests;

/// <summary>Backlog 3 (flick over/undershoot + sensitivity hint) and 5 (results by round context).</summary>
public sealed class AnalysisFlickAndContextTests
{
    private static readonly AnalysisConfig Config = new();
    private static readonly MouseCvars Cvars = new(2.2, 0.022, 0.022, 1);

    private static FlickEvent Flick(double amplitude, double? overshoot, bool scoped = false, int? target = 2) =>
        new(0, 1, 0, 60, 400, amplitude, false, null, null, target, 1, overshoot, null, scoped);

    [Fact]
    public void Systematic_overshoot_suggests_lower_sensitivity_with_edpi_and_cm360()
    {
        // amplitude 11°, passed the head by 1° → needed 10°, gain 1.1
        var flicks = Enumerable.Range(0, 20).Select(_ => Flick(11, 1)).ToList();
        var a = FlickTendencyAnalyzer.Compute(flicks, Cvars, 800, Config);

        Assert.Equal(20, a.AimedFlicks);
        Assert.Equal(20, a.Overshoots);
        Assert.Equal(1.1, a.MedianGain);
        Assert.Equal(10d, a.MedianRelativeErrorPct);
        Assert.Equal(FlickTendencyAnalyzer.Overshooting, a.Tendency);
        var adv = a.Advice;
        Assert.Equal("lower", adv.Action);
        Assert.Equal(2.0, adv.SuggestedSensitivity);
        Assert.Equal(1760d, adv.CurrentEdpi);
        Assert.Equal(1600d, adv.SuggestedEdpi);
        Assert.Equal(23.62, adv.CurrentCmPer360);
        Assert.Equal(25.97, adv.SuggestedCmPer360!.Value, 1);
        Assert.Equal(-9.1, adv.ChangePct);
        Assert.Contains("1760 → 1600", adv.Text);
        Assert.Contains(a.Insights, i => i.Id == "flick-sensitivity");
        Assert.Equal("medium_5to15deg", Assert.Single(a.ByAmplitude).Key);
    }

    [Fact]
    public void Systematic_undershoot_suggests_higher_sensitivity_and_works_without_dpi()
    {
        var flicks = Enumerable.Range(0, 20).Select(_ => Flick(9, -1)).ToList(); // needed 10°, gain 0.9
        var a = FlickTendencyAnalyzer.Compute(flicks, Cvars, null, Config);

        Assert.Equal(FlickTendencyAnalyzer.Undershooting, a.Tendency);
        Assert.Equal("raise", a.Advice.Action);
        Assert.Equal(2.44, a.Advice.SuggestedSensitivity);
        Assert.Null(a.Advice.SuggestedEdpi);
        Assert.Null(a.Advice.CurrentCmPer360);
        Assert.Contains("wpisz DPI", a.Advice.Text);
    }

    [Fact]
    public void Large_step_is_capped()
    {
        var flicks = Enumerable.Range(0, 20).Select(_ => Flick(20, 10)).ToList(); // gain 2.0
        var a = FlickTendencyAnalyzer.Compute(flicks, Cvars, 800, Config);
        Assert.Equal(-15d, a.Advice.ChangePct);
        Assert.Equal(1.87, a.Advice.SuggestedSensitivity);
    }

    [Fact]
    public void Only_long_flicks_off_target_is_technique_not_sensitivity()
    {
        var flicks = Enumerable.Range(0, 10).Select(_ => Flick(3, 0))
            .Concat(Enumerable.Range(0, 6).Select(_ => Flick(24, 4))) // needed 20°, gain 1.2
            .ToList();
        var a = FlickTendencyAnalyzer.Compute(flicks, Cvars, 800, Config);

        Assert.Equal(FlickTendencyAnalyzer.Balanced, a.Tendency);
        Assert.Equal("technique", a.Advice.Action);
        Assert.Null(a.Advice.SuggestedSensitivity);
        Assert.Equal(new[] { "small_lt5deg", "large_ge15deg" }, a.ByAmplitude.Select(b => b.Key));
    }

    [Fact]
    public void Too_few_scoped_or_unaimed_flicks_give_no_advice()
    {
        var flicks = Enumerable.Range(0, 5).Select(_ => Flick(11, 1))
            .Concat(Enumerable.Range(0, 20).Select(_ => Flick(11, 1, scoped: true)))
            .Concat(Enumerable.Range(0, 20).Select(_ => Flick(11, null, target: null)))
            .Concat(Enumerable.Range(0, 20).Select(_ => Flick(1, 0.5))) // below minimum amplitude
            .ToList();
        var a = FlickTendencyAnalyzer.Compute(flicks, Cvars, 800, Config);

        Assert.Equal(5, a.AimedFlicks);
        Assert.Equal(FlickTendencyAnalyzer.NoData, a.Tendency);
        Assert.Equal(FlickTendencyAnalyzer.NoData, a.Advice.Action);
        Assert.Empty(a.Insights);
    }

    [Fact]
    public void Dpi_is_read_from_the_log_metadata()
    {
        Assert.Equal(800, AnalysisMath.DpiFromMetadata("{\"Dpi\":800,\"GameCvars\":{}}"));
        Assert.Null(AnalysisMath.DpiFromMetadata("{\"Dpi\":null}"));
        Assert.Null(AnalysisMath.DpiFromMetadata("not json"));
        Assert.Null(AnalysisMath.DpiFromMetadata(null));
    }

    // ---------------- Round context ----------------

    private const string T = "Terrorist";
    private const string Ct = "CounterTerrorist";

    private static Cs2CombatEvent Death(int tick, int attacker, int victim, int hitGroup = 1) =>
        new("player_death", tick, $"p{attacker}", null, $"p{victim}", null, hitGroup, 100, "weapon_ak47", attacker, victim);

    private static Cs2CombatEvent Hurt(int tick, int attacker, int victim, int damage) =>
        new("player_hurt", tick, $"p{attacker}", null, $"p{victim}", null, 2, damage, "weapon_ak47", attacker, victim);

    private static RoundEconomy Eco(int round, string buyType, bool force = false) =>
        new(round, 0, null, T, null, null, null, null, null, 0, null, buyType, null, null, force, false, null);

    /// <summary>
    /// 2 rounds, local (1) and mate (4) on T vs 2 and 3 on CT. Round 1: local opens on 2, plants, mate dies → 1v1, local wins.
    /// Round 2: local dies first to 2, round lost.
    /// </summary>
    private static MatchInputs TwoRounds()
    {
        var frames = new List<Cs2PlayerStateSample>();
        foreach (var (uid, team) in new[] { (1, T), (4, T), (2, Ct), (3, Ct) })
        {
            for (var t = 0; t <= 4800; t += 4)
            {
                frames.Add(MatchFixture.Frame(t, 0, userId: uid, team: team));
            }
        }

        var combat = new[]
        {
            Hurt(700, 1, 2, 100), Death(700, 1, 2),
            Death(900, 3, 4),
            Hurt(1000, 1, 3, 60), Hurt(1001, 1, 3, 40), Death(1001, 1, 3, hitGroup: 2),
            Death(3100, 2, 1),
        };
        var fires = new[] { 700, 1000, 1001 }.Select(t => new Cs2WeaponFireEvent(t, "p1", null, "weapon_ak47", UserId: 1)).ToList();
        var demo = MatchFixture.Demo(
            frames,
            4800,
            new[] { 0, 2400 },
            fires: fires,
            combat: combat,
            economy: new[] { new Cs2EconomySnapshot(640, 1, null), new Cs2EconomySnapshot(3040, 2, null) },
            roundEnds: new[] { new Cs2RoundEndEvent(2000, 1, T, 0, 0, 1), new Cs2RoundEndEvent(4400, 2, Ct, 2, 0, 1) })
            with
            {
                ObjectiveEvents = new[] { new Cs2ObjectiveEvent("bomb_planted", 800, "p1", null, "A", 1) }
            };
        return MatchFixture.Inputs(demo, new List<MouseFrame>());
    }

    [Fact]
    public void Rounds_are_tagged_with_entry_post_plant_clutch_and_buy()
    {
        var economy = new EconomyFeatures(2, 2, new Dictionary<string, int>(), 1, 0, 0, 0, null, null, null, 1,
            new[] { Eco(1, "pistol"), Eco(2, "semi_buy", force: true) }, "");
        var a = RoundContextAnalyzer.Compute(TwoRounds(), economy, null, Config)!;

        Assert.Equal(2, a.Rounds);
        var r1 = a.RoundList[0];
        Assert.Equal(("T", true, true, false, 1, true), (r1.Side, r1.Entry, r1.PostPlant, r1.Retake, r1.ClutchVs, r1.Won));
        Assert.Equal((2, 0, 1, 200, 3, 3), (r1.Kills, r1.Deaths, r1.HeadshotKills, r1.Damage, r1.Shots, r1.Hits));
        Assert.Equal(new[] { "all", "t", "entry", "post_plant", "clutch", "clutch_1v1", "pistol" }, r1.Contexts);
        var r2 = a.RoundList[1];
        Assert.Equal(("T", true, false, (int?)null, false), (r2.Side, r2.Entry, r2.PostPlant, r2.ClutchVs, r2.Won));
        Assert.Equal(new[] { "all", "t", "entry", "force" }, r2.Contexts);

        var byKey = a.Contexts.ToDictionary(c => c.Key);
        Assert.Equal((2, 1, 0.5), (byKey["all"].Rounds, byKey["all"].Wins, byKey["all"].WinRate!.Value));
        Assert.Equal(100d, byKey["all"].Adr);
        Assert.Equal((1, 1d), (byKey["clutch_1v1"].Rounds, byKey["clutch_1v1"].WinRate!.Value));
        Assert.Equal(0d, byKey["force"].WinRate);
        Assert.Equal(0.5, byKey["entry"].SurvivalRate);
        Assert.False(byKey.ContainsKey("retake"));
        Assert.False(byKey.ContainsKey("ct"));
        Assert.Equal("Wszystkie rundy", byKey["all"].Label);
    }

    [Fact]
    public void Ct_side_alive_at_plant_is_a_retake()
    {
        var row = new RoundContextRow(3, "CT", "full_buy", false, false, true, false, 2, false, 0, 1, 0, 0, 0, 0, null, Array.Empty<string>());
        Assert.Equal(new[] { "all", "ct", "retake", "clutch", "clutch_1vx", "full_buy" }, RoundContextAnalyzer.ContextsOf(row));
    }

    [Fact]
    public void Features_report_carries_the_analysis_block()
    {
        var (mouse, frames) = MatchFixture.RotatingPlayer(1280, _ => 0);
        var inputs = MatchFixture.Inputs(MatchFixture.Demo(frames, 1280), mouse);
        var report = FeaturesPipeline.Compute(inputs, FeatureConfig.Default, null, null);

        Assert.NotNull(report.Analysis);
        Assert.Equal(AdvancedAnalysisCalculator.SchemaVersion, report.Analysis!.SchemaVersion);
        Assert.NotNull(report.Analysis.Spray);
        Assert.Equal(0, report.Analysis.Spray!.Sprays);
        Assert.Equal(SprayAnalyzer.VerdictNoData, report.Analysis.Spray.Verdict);
        Assert.NotNull(report.Analysis.FlickTendency);
        Assert.NotNull(report.Analysis.CrosshairPlacement);
        var json = System.Text.Json.JsonSerializer.Serialize(report, FeaturesPipeline.JsonOptions);
        Assert.Contains("\"Analysis\"", json);
    }
}
