using AimDNA.Ingest;

namespace AimDNA.Starter.Tests;

public class HltvRatingAndTrainingTests
{
    [Fact]
    public void Rating20_matches_published_Floppy_coefficients_on_a_known_vector()
    {
        var impact = HltvRating.ImpactFromRates(0.75, 0.15);
        var rating = HltvRating.Rating20(70, 0.75, 0.65, impact, 80);

        var rawImpact = HltvRating.ImpactKprCoef * 0.75 + HltvRating.ImpactAprCoef * 0.15 + HltvRating.ImpactIntercept;
        Assert.Equal(Math.Round(rawImpact, 3), impact);
        var expected =
            0.0073 * 70
            + 0.3591 * 0.75
            + -0.5329 * 0.65
            + 0.2372 * impact
            + 0.0032 * 80
            + 0.1587;
        Assert.Equal(Math.Round(expected, 3), rating);
        Assert.InRange(rating, 0.9, 1.4);
    }

    [Fact]
    public void Compute_uses_Role_style_kast_rate_0_to_1_as_percent()
    {
        var b = HltvRating.Compute(
            rounds: 20,
            kills: 16,
            deaths: 14,
            assists: 9,
            adr: 80.3,
            kastRate: 0.9,
            openingKills: 1,
            openingDeaths: 1,
            clutchWins: 1,
            clutchKills: 0);

        Assert.Equal(90, b.KastPercent);
        Assert.Equal(0.8, b.KillsPerRound);
        Assert.Equal(0.7, b.DeathsPerRound);
        Assert.True(b.Rating20 > 0.5);
        Assert.Equal(1, b.ClutchWins);
        Assert.Contains("Rating 2.0", b.Definition);
        Assert.Contains("Floppy", b.Definition);
    }

    [Fact]
    public void Situational_impact_rewards_opening_kills_and_clutch_wins()
    {
        var weak = HltvRating.ImpactFromOpeningsAndClutches(20, 0, 4, 0, 0);
        var strong = HltvRating.ImpactFromOpeningsAndClutches(20, 5, 1, 2, 3);
        Assert.True(strong > weak);
        Assert.InRange(strong, 0.8, 2.5);
    }

    [Fact]
    public void Training_recommendations_flag_low_kast_with_high_adr_and_scoped_jitter_rt()
    {
        var tips = TrainingRecommendations.Evaluate(new TrainingRecommendationInput(
            Rounds: 20,
            KastRate: 0.55,
            Adr: 95,
            SurvivalRate: 0.2,
            OpeningKills: 1,
            OpeningDeaths: 4,
            OpeningAttempts: 5,
            OpeningAttemptRate: 0.25,
            OpeningSuccessRate: 0.2,
            ClutchSituations: 1,
            ClutchWins: 0,
            ClutchWinRate: null,
            UtilityGrenadesPerRound: 1.2,
            MedianReactionTimeMs: 500,
            ScopedMedianRmsDeg: 0.1,
            CalmRmsDeg: 0.08,
            StressToCalmRatio: 1.2,
            Accuracy: 0.22,
            Shots: 200,
            CounterStrafeGoodRatio: 0.5,
            CounterStrafeEligible: 20,
            CrosshairWithin5Share: 0.5,
            PsychomotorScore: 55,
            CombatScore: 60,
            OverallScore: 58));

        Assert.InRange(tips.Count, TrainingRecommendations.MinInsights, TrainingRecommendations.MaxInsights);
        Assert.Contains(tips, t => t.Id == "kast-adr-mismatch");
        Assert.Contains(tips, t => t.Id == "scoped-jitter-rt");
        Assert.All(tips, t =>
        {
            Assert.False(string.IsNullOrWhiteSpace(t.Title));
            Assert.False(string.IsNullOrWhiteSpace(t.Detail));
            Assert.False(string.IsNullOrWhiteSpace(t.Area));
        });
    }

    [Fact]
    public void Pipeline_attaches_hltv_rating_and_training_recommendations_when_role_exists()
    {
        var role = new RoleFeatures(
            20, 12, 8, 16, 14, 9, 0.8, 0.7, 0.9, 0.3,
            new OpeningDuelFeatures(1, 1, 2, 0.1, null),
            new TradeFeatures(5, 0.312, 32, 0.156, 3, 0.214),
            new ClutchFeatures(1, 1, null, 0, Array.Empty<ClutchRound>()),
            new UtilityRoleFeatures(6, 10, 6, 5, 27, 1.35, 0.3, 13, 33, 1.67, 1, 0.5, 0, 0, 268, 13.4, 3, 0),
            new WeaponRoleFeatures(205, 8, 0.039, 4, 1, 0.062, 1, 0.05, 1),
            new SideRoleStats(12, 10, 9, null, null, null, null, 0, null),
            new SideRoleStats(8, 6, 5, null, null, null, null, 0, null),
            "test");

        var report = new MatchFeaturesReport
        {
            SchemaVersion = FeaturesPipeline.SchemaVersion,
            ConfigSchemaVersion = FeatureConfig.CurrentSchemaVersion,
            DemoJsonPath = "demo.json",
            MouseLogPath = "mouse.mll.gz",
            Display = DisplayProfile.Default,
            DisplaySource = "default",
            Series = new TickSeriesSummary(0, 100, 100, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 8),
            QualityFlags = Array.Empty<string>(),
            LimitationsNote = "test",
            Role = role
        };

        var tips = TrainingRecommendations.Evaluate(TrainingRecommendationsMapping.FromReport(report, 80.3));
        Assert.InRange(tips.Count, TrainingRecommendations.MinInsights, TrainingRecommendations.MaxInsights);

        var hltv = HltvRating.Compute(
            role.Rounds, role.Kills, role.Deaths, role.Assists, 80.3, role.KastRate,
            role.Opening.OpeningKills, role.Opening.OpeningDeaths, role.Clutch.Wins, role.Clutch.ClutchKills);
        Assert.Equal(90, hltv.KastPercent);
        Assert.True(hltv.Rating20 > 0.8);
        Assert.Equal(hltv.SituationalImpact, HltvRating.ImpactFromOpeningsAndClutches(20, 1, 1, 1, 0));
    }
}
