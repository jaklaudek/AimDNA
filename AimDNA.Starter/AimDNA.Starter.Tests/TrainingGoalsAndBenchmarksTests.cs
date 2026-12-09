using AimDNA.Ingest;

namespace AimDNA.Starter.Tests;

public class TrainingGoalsAndBenchmarksTests
{
    private static MatchMetricSnapshot Snap(int day, string metric, double value) =>
        new($"m{day}", new DateTimeOffset(2026, 11, day, 20, 0, 0, TimeSpan.Zero),
            new Dictionary<string, double> { [metric] = value });

    [Fact]
    public void Goal_is_achieved_when_required_matches_in_window_meet_threshold()
    {
        var goal = TrainingGoals.Find("goal-counter-strafe")!;
        var history = new[] { 0.30, 0.62, 0.70, 0.65, 0.50, 0.61 }
            .Select((v, i) => Snap(i + 1, MetricIds.CounterStrafeGoodRatio, v));

        var p = TrainingGoals.Evaluate(goal, history);

        Assert.Equal(GoalStatus.Achieved, p.Status);
        Assert.Equal(5, p.Window.Count);
        Assert.Equal("m2", p.Window[0].SessionId); // the oldest match dropped out of the window
        Assert.Equal(4, p.MatchesMet);
        Assert.Equal(0, p.MatchesToGo);
    }

    [Fact]
    public void Lower_is_better_goal_counts_matches_to_go_with_sliding_window()
    {
        var goal = TrainingGoals.Find("goal-reaction-time")!;
        // 2 of 5 under 350 ms → needs 2 more good matches (oldest misses fall out first).
        var history = new[] { 400.0, 380, 340, 360, 330 }
            .Select((v, i) => Snap(i + 1, MetricIds.MedianReactionTimeMs, v));

        var p = TrainingGoals.Evaluate(goal, history);

        Assert.Equal(GoalStatus.InProgress, p.Status);
        Assert.Equal(2, p.MatchesMet);
        Assert.Equal(2, p.MatchesToGo);
        Assert.Equal("poprawa", p.TrendLabel);
    }

    [Fact]
    public void Evaluate_sorts_history_by_date_and_ignores_matches_without_metric()
    {
        var goal = TrainingGoals.Find("goal-accuracy")!;
        var history = new List<MatchMetricSnapshot>
        {
            Snap(5, MetricIds.Accuracy, 0.25),
            Snap(1, MetricIds.Accuracy, 0.10),
            Snap(3, MetricIds.Adr, 80),
        };

        var p = TrainingGoals.Evaluate(goal, history);

        Assert.Equal(new[] { "m1", "m5" }, p.Window.Select(x => x.SessionId));
        Assert.Equal(3, p.EmptySlots);
    }

    [Fact]
    public void No_data_goal_reports_NoData()
    {
        var p = TrainingGoals.Evaluate(TrainingGoals.Find("goal-kast")!, Array.Empty<MatchMetricSnapshot>());
        Assert.Equal(GoalStatus.NoData, p.Status);
        Assert.Null(p.WindowAverage);
    }

    [Fact]
    public void Every_rule_id_in_goal_catalog_is_emitted_by_the_recommendation_engine()
    {
        // Guards against typos: goals must point at real TrainingRecommendations ids.
        var known = new HashSet<string>
        {
            "kast-adr-mismatch", "low-kast", "opening-deaths", "opening-rate-fail", "clutch-lose", "scoped-jitter-rt",
            "scoped-jitter", "slow-rt", "calm-jitter", "low-accuracy", "counter-strafe", "crosshair-placement",
            "tilt-stress", "psycho-low", "combat-low", "low-util", "low-survive", "warmup-dm", "vod-one-round", "kast-habit",
        };

        foreach (var goal in TrainingGoals.Catalog)
        {
            Assert.All(goal.TriggeredBy, id => Assert.Contains(id, known));
            Assert.NotEmpty(goal.Drills);
            Assert.InRange(goal.RequiredMatches, 1, goal.WindowMatches);
        }
    }

    [Fact]
    public void Plan_picks_goals_from_insights_skips_achieved_and_rotates_focus()
    {
        var insights = new[]
        {
            new TrainingInsight("counter-strafe", "a", "t", "d", "info"),
            new TrainingInsight("slow-rt", "a", "t", "d", "info"),
            new TrainingInsight("low-util", "a", "t", "d", "info"),
        };
        // Utility already achieved in 5/5 → should be skipped.
        var history = Enumerable.Range(1, 5).Select(i => new MatchMetricSnapshot($"m{i}", null,
            new Dictionary<string, double>
            {
                [MetricIds.UtilityGrenadesPerRound] = 1.5,
                [MetricIds.CounterStrafeGoodRatio] = 0.4,
                [MetricIds.MedianReactionTimeMs] = 420,
            })).ToList();

        var plan = TrainingGoals.BuildPlan(insights, history, maxGoals: 3, trainingDays: 4);

        Assert.Equal(new[] { "goal-counter-strafe", "goal-reaction-time" }, plan.Goals.Select(g => g.Goal.Id));
        Assert.Equal(4, plan.Days.Count);
        Assert.NotEqual(plan.Days[0].Focus, plan.Days[1].Focus);
        Assert.All(plan.Days, d => Assert.True(d.TotalMinutes >= 15));
    }

    [Fact]
    public void Snapshot_from_input_skips_missing_values_and_small_opening_samples()
    {
        var input = new TrainingRecommendationInput(
            Rounds: 20, KastRate: 0.7, Adr: 80, SurvivalRate: 0.3,
            OpeningKills: 1, OpeningDeaths: 0, OpeningAttempts: 1, OpeningAttemptRate: 0.05, OpeningSuccessRate: 1.0,
            ClutchSituations: 0, ClutchWins: 0, ClutchWinRate: null, UtilityGrenadesPerRound: 1.1,
            MedianReactionTimeMs: null, ScopedMedianRmsDeg: null, CalmRmsDeg: null, StressToCalmRatio: null,
            Accuracy: 0.2, Shots: 200, CounterStrafeGoodRatio: 0.6, CounterStrafeEligible: 30,
            CrosshairWithin5Share: null, PsychomotorScore: null, CombatScore: null, OverallScore: null);

        var s = MatchMetricSnapshot.FromInput("x", null, input, headshotKillShare: 0.5);

        Assert.False(s.Values.ContainsKey(MetricIds.MedianReactionTimeMs));
        Assert.False(s.Values.ContainsKey(MetricIds.OpeningSuccessRate)); // 1 attempt is noise
        Assert.Equal(0.5, s.Values[MetricIds.HeadshotKillShare]);
        Assert.Equal(80, s.Values[MetricIds.Adr]);
    }

    [Fact]
    public void Benchmarks_every_metric_has_all_tiers_and_monotonic_faceit_ladder()
    {
        foreach (var m in SkillBenchmarks.Metrics)
        {
            Assert.All(SkillBenchmarks.Tiers, t => Assert.NotNull(m.ForTier(t.Id)));
            var f5 = m.ForTier("faceit5")!.Value;
            var f8 = m.ForTier("faceit8")!.Value;
            var f10 = m.ForTier("faceit10")!.Value;
            if (m.HigherIsBetter)
            {
                Assert.True(f5 <= f8 && f8 <= f10, m.MetricId);
            }
            else
            {
                Assert.True(f5 >= f8 && f8 >= f10, m.MetricId);
            }

            Assert.False(string.IsNullOrWhiteSpace(m.Source));
        }
    }

    [Fact]
    public void Only_metabot_level10_values_are_marked_as_measured()
    {
        var measured = SkillBenchmarks.Metrics
            .SelectMany(m => m.Values.Where(v => !v.IsEstimate).Select(v => (m.MetricId, v.TierId)))
            .ToList();

        Assert.All(measured, x => Assert.Equal("faceit10", x.TierId));
        Assert.Contains((MetricIds.Adr, "faceit10"), measured);
        Assert.Equal(86.7, SkillBenchmarks.Find(MetricIds.Adr)!.ForTier("faceit10")!.Value);
    }

    [Fact]
    public void Compare_places_player_between_tiers_and_sorts_biggest_gap_first()
    {
        var player = new Dictionary<string, double>
        {
            [MetricIds.Adr] = 82,                       // FACEIT 8 level, below 10
            [MetricIds.MedianReactionTimeMs] = 450,     // below FACEIT 5 (lower is better)
            [MetricIds.HeadshotKillShare] = 0.55,       // FACEIT 10+
        };

        var result = SkillBenchmarks.Compare(player, "faceit10");

        Assert.Equal(3, result.Count);
        Assert.Equal(MetricIds.MedianReactionTimeMs, result[0].Metric.MetricId);
        Assert.Null(result[0].ReachedTier);
        Assert.Equal("poniżej FACEIT 5", result[0].Verdict);

        var adr = result.Single(r => r.Metric.MetricId == MetricIds.Adr);
        Assert.Equal("faceit8", adr.ReachedTier!.Id);
        Assert.Equal("faceit10", adr.NextTier!.Id);
        Assert.Equal(82 - 86.7, adr.GapToTarget!.Value, 6);

        var hs = result.Single(r => r.Metric.MetricId == MetricIds.HeadshotKillShare);
        Assert.Equal("faceit10", hs.ReachedTier!.Id);
        Assert.Null(hs.NextTier);
        Assert.True(hs.GapToTarget > 0);
    }
    [Fact]
    public void Offline_drills_link_to_valid_workshop_maps()
    {
        var drills = TrainingGoals.Catalog.SelectMany(g => g.Drills).Where(d => d.Minutes > 0).ToList();
        Assert.All(drills.Where(d => !d.Name.StartsWith("Przegląd", StringComparison.Ordinal)), d => Assert.NotNull(d.Map)); // przegląd VOD robi się w dashboardzie
        Assert.All(WorkshopMaps.All, m =>
        {
            Assert.Matches("^[0-9]{9,10}$", m.WorkshopId);
            Assert.StartsWith("https://steamcommunity.com/sharedfiles/filedetails/?id=", m.Url);
        });
        Assert.Equal(WorkshopMaps.All.Count, WorkshopMaps.All.Select(m => m.WorkshopId).Distinct().Count());
    }
}
