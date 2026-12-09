using AimDNA.Ingest;

namespace AimDNA.Starter;

internal static class TrainingRecommendationsMapping
{
    /// <summary>Maps a full features report into the rule-engine input.</summary>
    public static TrainingRecommendationInput FromReport(MatchFeaturesReport report, double? adrOverride = null)
    {
        var role = report.Role;
        var combat = report.Combat?.Overall;
        var cs = report.Combat?.CounterStrafe?.LeetifyStyle;
        var placement = report.Combat?.CrosshairPlacement;
        var jitter = report.Jitter;
        var dims = report.Profile?.Dimensions;
        var rounds = role?.Rounds
            ?? report.Economy?.RoundsWithEconomy
            ?? report.Combat?.ByRound?.Count
            ?? 0;
        double? adr = adrOverride;
        if (adr is null && combat is not null && rounds > 0)
        {
            adr = combat.Damage / (double)rounds;
        }

        return new TrainingRecommendationInput(
            Rounds: rounds,
            KastRate: role?.KastRate,
            Adr: adr,
            SurvivalRate: role?.SurvivalRate,
            OpeningKills: role?.Opening.OpeningKills ?? 0,
            OpeningDeaths: role?.Opening.OpeningDeaths ?? 0,
            OpeningAttempts: role?.Opening.Attempts ?? 0,
            OpeningAttemptRate: role?.Opening.AttemptRate,
            OpeningSuccessRate: role?.Opening.SuccessRate,
            ClutchSituations: role?.Clutch.Situations ?? 0,
            ClutchWins: role?.Clutch.Wins ?? 0,
            ClutchWinRate: role?.Clutch.WinRate,
            UtilityGrenadesPerRound: role?.Utility.GrenadesPerRound,
            MedianReactionTimeMs: report.ReactionTime?.MedianAcceptedReactionTimeMs,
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
            OverallScore: report.Profile?.Overall);
    }
}
