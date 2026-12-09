namespace AimDNA.Starter.Tests;

/// <summary>Fatigue during the match and the final counter-strafe / economy thresholds (2026-12-04).</summary>
public sealed class FatigueAnalysisTests
{
    private const int RoundTicks = 8000; // 125 s per round slot
    private const int FreezeTicks = 960; // 15 s
    private const int NormalLiveTicks = 2560; // 40 s
    private const int LongLiveTicks = 6400; // 100 s

    private static int Start(int round) => (round - 1) * RoundTicks;

    /// <summary>
    /// 26 rounds: 1–12 on T, 13–24 on CT, 25–26 overtime. Rounds 5 and 17 last 100 s (long). Ten AK shots per round;
    /// 5 hits per round in the 1st half, 2 per round afterwards. RT 240–260 ms in the 1st half, 330–350 ms afterwards.
    /// </summary>
    private static (MatchInputs Inputs, ReactionTimeResult Rt, CombatFeatureSet Combat) Match(
        int rounds = 26,
        Func<int, string>? side = null,
        string? modeLabel = null,
        bool secondHalfWorse = true)
    {
        side ??= r => r <= 12 || r > 24 ? "Terrorist" : "CounterTerrorist";
        var endTick = rounds * RoundTicks;
        var frames = new List<Cs2PlayerStateSample>();
        for (var t = 0; t < endTick; t += 4)
        {
            frames.Add(MatchFixture.Frame(t, 0, team: side(t / RoundTicks + 1)));
        }

        var starts = new List<int>();
        var economy = new List<Cs2EconomySnapshot>();
        var ends = new List<Cs2RoundEndEvent>();
        var fires = new List<Cs2WeaponFireEvent>();
        var combat = new List<Cs2CombatEvent>();
        var samples = new List<ReactionTimeSample>();
        for (var r = 1; r <= rounds; r++)
        {
            var s = Start(r);
            starts.Add(s);
            economy.Add(new Cs2EconomySnapshot(s + FreezeTicks, r, null));
            var live = r is 5 or 17 ? LongLiveTicks : NormalLiveTicks;
            ends.Add(new Cs2RoundEndEvent(s + FreezeTicks + live, r, "Terrorist", 1, 0, 1));
            var worse = secondHalfWorse && r > 12;
            for (var k = 0; k < 10; k++)
            {
                var tick = s + FreezeTicks + 200 + k * 40;
                fires.Add(new Cs2WeaponFireEvent(tick, "p1", null, "weapon_ak47", MatchFixture.LocalUserId));
                if (k < (worse ? 2 : 5))
                {
                    combat.Add(new Cs2CombatEvent("player_hurt", tick, "p1", null, "p2", null, 2, 27, "weapon_ak47", MatchFixture.LocalUserId, 2));
                }
            }

            for (var k = 0; k < 3; k++)
            {
                var onset = s + FreezeTicks + 100 + k * 300;
                var rt = (worse ? 330 : 240) + 10 * k;
                samples.Add(new ReactionTimeSample(null, onset, onset * 1000d / 64d, null, rt, "accepted"));
            }
        }

        var demo = MatchFixture.Demo(frames, endTick, starts, fires, combat, economy, ends) with { GameModeLabel = modeLabel };
        var inputs = MatchFixture.Inputs(demo, Array.Empty<MouseFrame>());
        var rtResult = new ReactionTimeResult(samples, samples.Count, 0, 0, null, null, 120, 1000, "test");
        return (inputs, rtResult, CombatFeatures.Compute(inputs, FeatureConfig.Default, null));
    }

    [Fact]
    public void Second_half_drop_in_reaction_and_accuracy_is_detected_as_fatigue()
    {
        var (inputs, rt, combat) = Match();

        var f = FatigueAnalyzer.Compute(inputs, new AnalysisConfig(), rt, combat, null, CounterStrafeThresholds.Default)!;

        Assert.Equal(26, f.Rounds);
        Assert.Equal((12, "side_switch", 24, 2), (f.HalfLengthRounds, f.HalfLengthSource, f.RegulationRounds, f.OvertimeRounds));
        var half = f.Comparisons.Where(c => c.Id == "half").ToDictionary(c => c.Metric);
        Assert.Equal("worse", half["rt"].Verdict);
        Assert.Equal(250d, half["rt"].BaselineValue);
        Assert.Equal(340d, half["rt"].TestValue);
        Assert.True(half["rt"].PValue < 0.001);
        Assert.Equal("worse", half["accuracy"].Verdict);
        Assert.Equal((0.5, 0.2), (half["accuracy"].BaselineValue, half["accuracy"].TestValue));
        Assert.Equal("insufficient_data", half["counter_strafe"].Verdict); // no running before the shots
        Assert.Equal("insufficient_data", half["placement"].Verdict); // no FOV openings passed
        Assert.Equal("fatigue_likely", f.Verdict);
        Assert.Contains(f.Insights, i => i.Id == "fatigue-half-rt" && i.Severity == "warning");
        Assert.Contains(f.Insights, i => i.Id == "fatigue-half-accuracy");
        Assert.True(f.Trends.Single(t => t.Metric == "rt").SlopePer10Min > 0);
    }

    [Fact]
    public void Overtime_and_long_rounds_are_grouped()
    {
        var (inputs, rt, combat) = Match();

        var f = FatigueAnalyzer.Compute(inputs, new AnalysisConfig(), rt, combat, null, CounterStrafeThresholds.Default)!;

        Assert.Equal(2, f.LongRounds);
        Assert.Equal(new[] { 6, 18 }, f.RoundList.Where(r => r.AfterLongRound == true).Select(r => r.RoundIndex));
        Assert.Null(f.RoundList[0].AfterLongRound);
        Assert.Equal(100d, f.RoundList[4].LiveSeconds);
        Assert.Equal(new[] { 3, 3 }, f.RoundList.Where(r => r.Segment == FatigueAnalyzer.Overtime).Select(r => r.Half));
        var segments = f.Segments.ToDictionary(s => s.Key);
        Assert.Equal(24, segments[FatigueAnalyzer.Regulation].Rounds);
        Assert.Equal(2, segments[FatigueAnalyzer.Overtime].Rounds);
        Assert.Equal(2, segments[FatigueAnalyzer.AfterLong].Rounds);
        Assert.Equal(23, segments[FatigueAnalyzer.AfterShort].Rounds);
        // Overtime has only 6 RT samples and 20 shots: the accuracy comparison stays below the minimum sample size.
        Assert.Equal("insufficient_data", f.Comparisons.Single(c => c.Id == "overtime" && c.Metric == "accuracy").Verdict);
    }

    [Fact]
    public void Stable_match_has_no_fatigue_signal()
    {
        var (inputs, rt, combat) = Match(secondHalfWorse: false);

        var f = FatigueAnalyzer.Compute(inputs, new AnalysisConfig(), rt, combat, null, CounterStrafeThresholds.Default)!;

        Assert.Equal("no_signal", f.Verdict);
        Assert.All(f.Comparisons.Where(c => c.Verdict != "insufficient_data"), c => Assert.Equal("stable", c.Verdict));
        Assert.Contains(f.Insights, i => i.Id == "fatigue-stable");
    }

    [Fact]
    public void Half_length_falls_back_to_mode_default_without_side_switch()
    {
        var (ct, _, _) = Match(rounds: 10, side: _ => "CounterTerrorist");
        var (wingman, _, _) = Match(rounds: 10, side: _ => "CounterTerrorist", modeLabel: "wingman");

        var a = FatigueAnalyzer.Compute(ct, new AnalysisConfig(), null, null, null, CounterStrafeThresholds.Default)!;
        var b = FatigueAnalyzer.Compute(wingman, new AnalysisConfig(), null, null, null, CounterStrafeThresholds.Default)!;
        var c = FatigueAnalyzer.Compute(ct, new AnalysisConfig { FatigueHalfRounds = 4 }, null, null, null, CounterStrafeThresholds.Default)!;

        Assert.Equal((12, "mode_default"), (a.HalfLengthRounds, a.HalfLengthSource));
        Assert.Equal((8, "mode_default"), (b.HalfLengthRounds, b.HalfLengthSource));
        Assert.Equal((4, "config"), (c.HalfLengthRounds, c.HalfLengthSource));
        Assert.Equal("insufficient_data", a.Verdict); // no RT, no shots
        Assert.DoesNotContain(a.Segments, s => s.Key == FatigueAnalyzer.SecondHalf);
    }

    [Fact]
    public void Fatigue_block_is_part_of_the_advanced_analysis()
    {
        var (inputs, rt, combat) = Match();

        var analysis = AdvancedAnalysisCalculator.Compute(inputs, FeatureConfig.Default, syncOk: false, null, null, null, rt, combat);

        Assert.Equal("analysis-v2", analysis.SchemaVersion);
        Assert.NotNull(analysis.Fatigue);
        Assert.Contains(analysis.Insights, i => i.Area == "Zmęczenie");
    }

    [Fact]
    public void Statistics_helpers_match_reference_values()
    {
        var low = Enumerable.Range(0, 10).Select(i => 200d + i).ToList();
        var high = Enumerable.Range(0, 10).Select(i => 300d + i).ToList();

        Assert.Equal(1d, FatigueStats.MannWhitneyP(low, low), 3);
        Assert.True(FatigueStats.MannWhitneyP(low, high) < 0.001);
        Assert.Equal(0.975, FatigueStats.NormalCdf(1.96), 3);
        // 50/100 vs 20/100: z ≈ 4.40.
        Assert.True(FatigueStats.TwoProportionP(50, 100, 20, 100) < 0.0001);
        Assert.True(FatigueStats.TwoProportionP(50, 100, 45, 100) > 0.4);
        Assert.Equal(3d, FatigueStats.TheilSenSlope(new[] { (0d, 1d), (1d, 4d), (2d, 7d), (3d, 100d), (4d, 13d) })!.Value, 6);
    }

    // ------------------------------------------------------------ final thresholds (DECISIONS 2026-12-04)

    private static MatchInputs Moving(Func<int, double> speed, Func<int, bool> ducking, IReadOnlyList<Cs2WeaponFireEvent> fires)
    {
        var frames = new List<Cs2PlayerStateSample>();
        for (var t = 0; t <= 4000; t += 4)
        {
            frames.Add(MatchFixture.Frame(t, 0, ducking: ducking(t)) with { VelocityX = speed(t), VelocityY = 0 });
        }

        return MatchFixture.Inputs(MatchFixture.Demo(frames, 4000, new[] { 0 }, fires), Array.Empty<MouseFrame>());
    }

    [Fact]
    public void Shift_walk_speed_is_not_a_good_counter_strafe_and_crouched_shots_are_not_candidates()
    {
        // AK max 215: walk = 52 % = 111.8 u/s (> 0.5 × 215 = 107.5); 100 u/s = decelerating shot read high by 4-tick averaging.
        double Speed(int t) => t is > 996 and <= 1000 ? 111.8 : t is > 1996 and <= 2000 ? 100 : t is > 2996 and <= 3000 ? 0 : 215;
        var fires = new[]
        {
            new Cs2WeaponFireEvent(1000, "p1", null, "weapon_ak47", 1),
            new Cs2WeaponFireEvent(2000, "p1", null, "weapon_ak47", 1),
            new Cs2WeaponFireEvent(3000, "p1", null, "weapon_ak47", 1)
        };
        var inputs = Moving(Speed, t => t is > 2900 and <= 3000, fires);

        var shots = CombatFeatures.ClassifyCounterStrafeShots(inputs, fires, CounterStrafeThresholds.Default);
        var ls = CombatFeatures.CounterStrafe(inputs, fires, CounterStrafeThresholds.Default).LeetifyStyle!;

        Assert.Equal(new[] { false, true, false }, shots.Select(s => s.LeetifyGood));
        Assert.True(shots[2].Ducking);
        Assert.False(shots[2].LeetifyEligible);
        Assert.Equal((2, 1, 1), (ls.EligibleShots, ls.GoodShots, ls.CrouchedShots));

        var keepCrouch = CombatFeatures.CounterStrafe(inputs, fires, CounterStrafeThresholds.Default with { LeetifyExcludeDucking = false });
        Assert.Equal(3, keepCrouch.LeetifyStyle!.EligibleShots);
    }

    [Fact]
    public void Final_counter_strafe_and_economy_defaults()
    {
        var cs = CounterStrafeThresholds.Default;
        Assert.Equal((5.0, 4, 0.5, 0.5, 0.34, true),
            (cs.MaxSpeedUnitsPerSecond, cs.LookbackTicks, cs.LeetifyMovingSpeedFraction, cs.LeetifyGoodSpeedFraction, cs.AccurateSpeedFraction,
                cs.LeetifyExcludeDucking));

        var eco = new EconomyConfig();
        // AK-47 2700 + kevlar & helmet 1000 + default pistol 200 = 3900 → full buy; one item less is a semi-buy.
        Assert.Equal(EconomyCalculator.FullBuy, EconomyCalculator.Classify(3900, false, eco));
        Assert.Equal(EconomyCalculator.SemiBuy, EconomyCalculator.Classify(3700, false, eco));
        Assert.Equal(EconomyCalculator.SemiEco, EconomyCalculator.Classify(1850, false, eco));
        Assert.Equal(EconomyCalculator.Eco, EconomyCalculator.Classify(850, false, eco));
        Assert.Equal(AimDNA.Ingest.TeamEconomy.FullBuyMinEquipment, eco.FullBuyMinEquipment);
        Assert.Equal(new[] { 1, 13 }, eco.PistolRoundsFor("competitive").OrderBy(x => x));
        Assert.Equal(new[] { 1, 9 }, eco.PistolRoundsFor("wingman").OrderBy(x => x));
        Assert.Equal(new[] { 1, 16 }, (eco with { PistolRounds = new[] { 1, 16 } }).PistolRoundsFor("wingman").OrderBy(x => x));
    }
}
