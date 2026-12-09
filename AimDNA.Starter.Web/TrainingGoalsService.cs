using AimDNA.Ingest;

namespace AimDNA.Starter.Web;

/// <summary>
/// Strona „Cele”: zbiera metryki z historii meczów, liczy postęp celów treningowych,
/// buduje plan tygodnia i porównuje średnie gracza z progami FACEIT 5/8/10 i pro (<see cref="SkillBenchmarks"/>).
/// Z <see cref="FeatureDashboardService"/> bierze tylko rekomendacje.
/// </summary>
internal sealed class TrainingGoalsService
{
    private readonly FeaturesCatalogService _catalog;
    private readonly FeatureDashboardService _dashboard;

    public TrainingGoalsService(FeaturesCatalogService catalog, FeatureDashboardService dashboard)
    {
        _catalog = catalog;
        _dashboard = dashboard;
    }

    /// <summary>Snapshoty metryk dla wszystkich meczów w katalogu, od najstarszego.</summary>
    public IReadOnlyList<MatchMetricSnapshot> GetHistory()
    {
        var list = new List<MatchMetricSnapshot>();
        foreach (var summary in _catalog.GetSummaries())
        {
            var bundle = _catalog.GetBundle(summary.Id);
            if (bundle is null)
            {
                continue;
            }

            list.Add(BuildSnapshot(summary.Id, summary.EndedUtc, bundle));
        }

        return list
            .Select((s, i) => (s, i))
            .OrderBy(x => x.s.PlayedUtc ?? DateTimeOffset.MinValue)
            .ThenBy(x => x.i)
            .Select(x => x.s)
            .ToList();
    }

    public TrainingGoalsViewModel Build(int recentMatches = 10, string targetTierId = "faceit10")
    {
        var history = GetHistory();
        var recent = history.TakeLast(Math.Max(1, recentMatches)).ToList();

        // Rekomendacje z ostatnich 5 meczów: częściej powtarzające się problemy idą pierwsze.
        var insights = history
            .TakeLast(5)
            .Reverse()
            .SelectMany((s, order) => _dashboard.GetTrainingRecommendations(s.SessionId)
                .Select(r => (Insight: new TrainingInsight(r.Id, r.Area, r.Title, r.Detail, r.Severity), Order: order)))
            .GroupBy(x => x.Insight.Id)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Min(x => x.Order))
            .Select(g => (Insight: g.First().Insight, Count: g.Count()))
            .ToList();

        var plan = TrainingGoals.BuildPlan(insights.Select(x => x.Insight), history);
        var allGoals = TrainingGoals.Catalog.Select(g => TrainingGoals.Evaluate(g, history)).ToList();

        var averages = Average(recent);
        var benchmarks = SkillBenchmarks.Compare(averages, targetTierId);

        return new TrainingGoalsViewModel(
            history.Count,
            recent.Count,
            insights.Select(x => new RecurringInsight(x.Insight, x.Count)).ToList(),
            plan,
            allGoals,
            averages,
            benchmarks,
            targetTierId);
    }

    /// <summary>Średnia każdej metryki po meczach, w których była dostępna.</summary>
    internal static IReadOnlyDictionary<string, double> Average(IEnumerable<MatchMetricSnapshot> snapshots)
    {
        return snapshots
            .SelectMany(s => s.Values)
            .GroupBy(kv => kv.Key)
            .ToDictionary(g => g.Key, g => g.Average(kv => kv.Value));
    }

    internal static MatchMetricSnapshot BuildSnapshot(string sessionId, DateTimeOffset? playedUtc, FeaturesCatalogService.FeatureBundle bundle)
    {
        var f = bundle.Features;
        var role = f.Role;
        var combat = f.Combat?.Overall;
        var cs = f.Combat?.CounterStrafe?.LeetifyStyle;
        var placement = f.Combat?.CrosshairPlacement;
        var jitter = f.Jitter;
        var dims = f.Profile?.Dimensions;
        var rounds = role?.Rounds ?? 0;

        double? adr = null;
        if (combat?.Damage is int dmg && rounds > 0)
        {
            adr = dmg / (double)rounds;
        }
        else if (f.HltvRating is { Adr: > 0 } hltv)
        {
            adr = hltv.Adr;
        }
        else if (f.LocalPlayerName is { } ln)
        {
            adr = bundle.Parsed?.BehavioralProfiles?
                .FirstOrDefault(p => string.Equals(p.PlayerName, ln, StringComparison.OrdinalIgnoreCase))?.Adr;
        }

        var input = new TrainingRecommendationInput(
            Rounds: rounds,
            KastRate: role?.KastRate,
            Adr: adr,
            SurvivalRate: role?.SurvivalRate,
            OpeningKills: role?.Opening?.OpeningKills ?? 0,
            OpeningDeaths: role?.Opening?.OpeningDeaths ?? 0,
            OpeningAttempts: role?.Opening?.Attempts ?? 0,
            OpeningAttemptRate: role?.Opening?.AttemptRate,
            OpeningSuccessRate: role?.Opening?.SuccessRate,
            ClutchSituations: role?.Clutch?.Situations ?? 0,
            ClutchWins: role?.Clutch?.Wins ?? 0,
            ClutchWinRate: role?.Clutch?.WinRate,
            UtilityGrenadesPerRound: role?.Utility?.GrenadesPerRound,
            MedianReactionTimeMs: f.ReactionTime?.MedianAcceptedReactionTimeMs,
            ScopedMedianRmsDeg: jitter is { ScopedStillWindows: >= 20 } ? jitter.ScopedMedianDetrendedRmsDeg : null,
            CalmRmsDeg: jitter?.CalmMedianDetrendedRmsDeg,
            StressToCalmRatio: jitter is { StressWindows: >= 10 } ? jitter.StressToCalmRmsRatio : null,
            Accuracy: combat is { Shots: >= 10 } ? combat.Accuracy : null,
            Shots: combat?.Shots,
            CounterStrafeGoodRatio: cs is { EligibleShots: >= 10 } ? cs.GoodRatio : null,
            CounterStrafeEligible: cs?.EligibleShots,
            CrosshairWithin5Share: placement?.ShareWithin5Deg,
            PsychomotorScore: dims?.Psychomotor,
            CombatScore: dims?.Combat,
            OverallScore: f.Profile?.Overall);

        double? hsShare = null;
        if (f.Combat?.Ttk?.KillList is { Count: >= 5 } kills)
        {
            hsShare = kills.Count(k => k.Headshot) / (double)kills.Count;
        }

        double? kd = role is { Deaths: > 0 } ? role.Kills / (double)role.Deaths : null;
        double? kpr = role is { Rounds: > 0 } ? role.KillsPerRound : null;

        return MatchMetricSnapshot.FromInput(sessionId, playedUtc, input, f.MapName, hsShare, kd, kpr);
    }
}

internal sealed record RecurringInsight(TrainingInsight Insight, int MatchesSeen);

internal sealed record TrainingGoalsViewModel(
    int TotalMatches,
    int RecentMatches,
    IReadOnlyList<RecurringInsight> Insights,
    TrainingPlan Plan,
    IReadOnlyList<TrainingGoalProgress> AllGoals,
    IReadOnlyDictionary<string, double> RecentAverages,
    IReadOnlyList<BenchmarkComparison> Benchmarks,
    string TargetTierId);
