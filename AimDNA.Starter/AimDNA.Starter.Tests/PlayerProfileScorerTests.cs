using System.Text.Json;
using AimDNA.Starter;

namespace AimDNA.Starter.Tests;

public sealed class PlayerProfileScorerTests
{
    [Fact]
    public void ScoreLowerIsBetter_interpolates_between_anchors()
    {
        Assert.Equal(100d, PlayerProfileScorer.ScoreLowerIsBetter(0.05, 0.05, 0.2));
        Assert.Equal(0d, PlayerProfileScorer.ScoreLowerIsBetter(0.25, 0.05, 0.2));
        var mid = PlayerProfileScorer.ScoreLowerIsBetter(0.125, 0.05, 0.2);
        Assert.InRange(mid, 49d, 51d);
    }

    [Fact]
    public void Interpolate_works_in_both_directions_and_clamps()
    {
        Assert.Equal(0d, PlayerProfileScorer.Interpolate(700, 600, 250));
        Assert.Equal(100d, PlayerProfileScorer.Interpolate(200, 600, 250));
        Assert.Equal(50d, PlayerProfileScorer.Interpolate(0.55, 0.1, 1.0), 6);
        Assert.Equal(0d, PlayerProfileScorer.Interpolate(0.0, 0.1, 1.0));
    }

    [Fact]
    public void Missing_metrics_leave_every_dimension_neutral_and_flag_all_components()
    {
        var profile = PlayerProfileScorer.Score(MinimalReport(), FeatureConfig.Default);

        Assert.Equal(50d, profile.Dimensions.Psychomotor);
        Assert.Equal(50d, profile.Dimensions.Tactical);
        Assert.Equal(50d, profile.Dimensions.Combat);
        Assert.Equal(50d, profile.Dimensions.StressTilt);
        Assert.Equal(50d, profile.Dimensions.Strategic);
        Assert.All(profile.Components, c =>
        {
            Assert.True(c.Missing);
            Assert.Null(c.NormalizedScore);
            Assert.Equal(0d, c.Contribution);
        });
        Assert.Equal("Zbalansowany gracz", profile.Archetype);
    }

    [Fact]
    public void Missing_components_are_dropped_and_the_remaining_weights_renormalise()
    {
        var report = MinimalReport() with
        {
            ReactionTime = new ReactionTimeResult(Array.Empty<ReactionTimeSample>(), 0, 0, 0, null, 425, 120, 1000, "t")
        };
        var psychomotor = PlayerProfileScorer.Score(report, FeatureConfig.Default).Breakdown
            .Single(b => b.Dimension == PlayerProfileScorer.PsychomotorKey);

        var rt = psychomotor.Components.Single(c => c.Metric == "ReactionTime.MedianAcceptedMs");
        Assert.Equal(50d, rt.NormalizedScore);
        Assert.Equal(1d, rt.EffectiveWeight);
        Assert.Equal(50d, rt.Contribution);
        Assert.Equal(50d, psychomotor.Score);
        Assert.Equal(1, psychomotor.ComponentsUsed);
        Assert.Equal(3, psychomotor.ComponentsMissing);
    }

    [Fact]
    public void Premier_like_features_produce_bounded_scores_and_a_consistent_breakdown()
    {
        var profile = PlayerProfileScorer.Score(PremierLikeReport(), FeatureConfig.Default);

        Assert.InRange(profile.Dimensions.Psychomotor, 60, 95);
        Assert.InRange(profile.Dimensions.Tactical, 45, 90);
        Assert.InRange(profile.Dimensions.Combat, 40, 85);
        Assert.InRange(profile.Dimensions.StressTilt, 50, 100);
        Assert.InRange(profile.Dimensions.Strategic, 40, 90);
        Assert.InRange(profile.Overall, 50, 85);
        Assert.InRange(profile.TiltMeter, 0, 50);
        Assert.False(string.IsNullOrWhiteSpace(profile.Archetype));

        Assert.Equal(5, profile.Breakdown.Count);
        foreach (var dim in profile.Breakdown)
        {
            var used = dim.Components.Where(c => !c.Missing).ToList();
            Assert.NotEmpty(used);
            Assert.Equal(1d, used.Sum(c => c.EffectiveWeight), 3);
            Assert.Equal(dim.Score, used.Sum(c => c.Contribution), 1);
            Assert.All(used, c =>
            {
                Assert.NotNull(c.RawValue);
                Assert.InRange(c.NormalizedScore!.Value, 0, 100);
                Assert.False(string.IsNullOrWhiteSpace(c.Label));
                Assert.False(string.IsNullOrWhiteSpace(c.Unit));
                Assert.False(string.IsNullOrWhiteSpace(c.Source));
                Assert.NotEqual(c.PoorAnchor, c.ExcellentAnchor);
            });
        }

        Assert.Equal(
            profile.Dimensions.Psychomotor,
            profile.Breakdown.Single(b => b.Dimension == PlayerProfileScorer.PsychomotorKey).Score);
    }

    [Fact]
    public void Both_counter_strafe_definitions_and_scoped_jitter_are_scored()
    {
        var profile = PlayerProfileScorer.Score(PremierLikeReport(), FeatureConfig.Default);
        var tactical = profile.Breakdown.Single(b => b.Dimension == PlayerProfileScorer.TacticalKey);

        var good = tactical.Components.Single(c => c.Metric == "Combat.CounterStrafe.LeetifyStyle.GoodRatio");
        Assert.Equal(0.625, good.RawValue!.Value, 6);
        Assert.Equal((0.625 - 0.30) / 0.55 * 100, good.NormalizedScore!.Value, 1);

        var strict = tactical.Components.Single(c => c.Metric == "Combat.CounterStrafe.CounterStrafeRate");
        Assert.Equal(0.0667, strict.RawValue!.Value, 4);
        Assert.InRange(strict.NormalizedScore!.Value, 15, 20);

        var scoped = profile.Breakdown.Single(b => b.Dimension == PlayerProfileScorer.PsychomotorKey)
            .Components.Single(c => c.Metric == "Jitter.ScopedMedianDetrendedRmsDeg");
        Assert.False(scoped.Missing);
        Assert.Equal(0.0327, scoped.RawValue!.Value, 4);
        Assert.Equal("lower_is_better", scoped.Direction);
    }

    [Fact]
    public void Scoped_jitter_and_counter_strafe_need_enough_samples()
    {
        var report = PremierLikeReport();
        report = report with
        {
            Jitter = report.Jitter! with { ScopedStillWindows = 5 },
            Combat = report.Combat! with
            {
                CounterStrafe = report.Combat.CounterStrafe with
                {
                    LeetifyStyle = report.Combat.CounterStrafe.LeetifyStyle! with { EligibleShots = 4 }
                }
            }
        };

        var profile = PlayerProfileScorer.Score(report, FeatureConfig.Default);

        Assert.True(Find(profile, "Jitter.ScopedMedianDetrendedRmsDeg").Missing);
        Assert.True(Find(profile, "Combat.CounterStrafe.LeetifyStyle.GoodRatio").Missing);
        Assert.True(Find(profile, "Combat.CounterStrafe.LeetifyStyle.AccurateRatio").Missing);
        Assert.False(Find(profile, "Combat.CounterStrafe.CounterStrafeRate").Missing);
    }

    [Fact]
    public void Json_carries_the_per_component_breakdown_per_dimension()
    {
        var profile = PlayerProfileScorer.Score(PremierLikeReport(), FeatureConfig.Default);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(profile));
        var root = doc.RootElement;

        Assert.Equal("profile-v3", root.GetProperty("SchemaVersion").GetString());
        Assert.False(root.TryGetProperty("Components", out _));
        var breakdown = root.GetProperty("Breakdown");
        Assert.Equal(5, breakdown.GetArrayLength());
        var first = breakdown[0].GetProperty("Components")[0];
        foreach (var field in new[] { "Metric", "Label", "RawValue", "NormalizedScore", "Weight", "EffectiveWeight", "Contribution", "Unit", "Source" })
        {
            Assert.True(first.TryGetProperty(field, out _), field);
        }
    }

    [Fact]
    public void Config_rejects_equal_anchors_and_negative_weights()
    {
        var bad = FeatureConfig.Default with
        {
            Profile = new ProfileScoringConfig
            {
                Combat = new CombatScoringConfig { Accuracy = ScoreComponentConfig.Of(0.2, 0.3, 0.3) }
            }
        };
        Assert.Throws<InvalidOperationException>(bad.Validate);

        var negative = FeatureConfig.Default with
        {
            Profile = new ProfileScoringConfig
            {
                Tactical = new TacticalScoringConfig { CrosshairShare = ScoreComponentConfig.Of(-1, 0.1, 0.9) }
            }
        };
        Assert.Throws<InvalidOperationException>(negative.Validate);
    }

    [Fact]
    public void Default_scoring_config_round_trips_through_json()
    {
        var json = JsonSerializer.Serialize(FeatureConfig.Default.Profile);
        var back = JsonSerializer.Deserialize<ProfileScoringConfig>(json)!;

        Assert.Equal(FeatureConfig.Default.Profile.Psychomotor.ReactionTime, back.Psychomotor.ReactionTime);
        Assert.Equal(FeatureConfig.Default.Profile.Tactical.CounterStrafeGood, back.Tactical.CounterStrafeGood);
    }

    private static ProfileComponentScore Find(MatchPlayerProfile profile, string metric) =>
        profile.Components.Single(c => c.Metric == metric);

    private static MatchFeaturesReport PremierLikeReport() =>
        MinimalReport() with
        {
            Jitter = new JitterFeatures(
                100, 14028, 1262, 1154, 108,
                27, 0.0665, 0.0792, 1.19,
                0, 0, 13.75, 14.1, "note",
                ScopedStillWindows: 124,
                ScopedMedianDetrendedRmsDeg: 0.0327,
                ScopedMedianPathSpeedDegPerSecond: 7.06),
            Overshoot = new OvershootFeatures(
                5, 734, 360, 43, 160, 127, 0.173, 0.9, 40,
                3, 3, 1, 2, 3.5, 9, 4.7, Array.Empty<FlickEvent>(), "note"),
            ViewValidation = PassedView(),
            ReactionTime = new ReactionTimeResult(
                Array.Empty<ReactionTimeSample>(),
                10, 6, 11, 371.5, 336.7,
                120, 1000, "test",
                EngagementCount: 28),
            Combat = new CombatFeatureSet(
                new AccuracyStats("all", 212, 51, 5, 16, 5, 1605, 0.2406, 0.098),
                Array.Empty<AccuracyStats>(),
                Array.Empty<AccuracyStats>(),
                new CounterStrafeFeatures(
                    MaxSpeedUnitsPerSecond: 5,
                    LookbackTicks: 4,
                    MovingSpeedUnitsPerSecond: 100,
                    MovingLookbackMs: 500,
                    GunShots: 212,
                    GunShotsStill: 18,
                    StillShotRate: 0.0849,
                    FirstShots: 60,
                    FirstShotsStill: 8,
                    FirstShotStillRate: 0.1333,
                    FirstShotsAfterMoving: 45,
                    CounterStrafes: 3,
                    CounterStrafeRate: 0.0667,
                    ShotsWithoutVelocity: 0,
                    MedianSpeedAtFirstShot: 91.2,
                    LeetifyStyle: new CounterStrafeLeetifyStyle(0.5, 0.6, 0.34, 40, 25, 0.625, 11, 0.275, 2, 0.05, "note")),
                new TtkFeatures(16, 12, 523.4, 577.6, 10000, Array.Empty<KillRecord>()),
                new CrosshairPlacementFeatures(14, 4.0, 7.6, 2.4, 2.3, 55.5, 0.6429, "note")),
            Economy = new EconomyFeatures(
                20, 20,
                new Dictionary<string, int>(),
                6, 3, 18, 3, 2547, 3242, -353, 13, Array.Empty<RoundEconomy>(), "note"),
            InputActivity = new InputActivityFeatures(
                100, 0, 50,
                new[]
                {
                    new PhaseActivity("round_live", 1000, 100, 500, 72, 20, 70),
                    new PhaseActivity(InputActivity.EngagementPhase, 80, 50, 100, 236, 80, 150)
                },
                300, 1000, Array.Empty<KeyDwellStats>(), 100, 1000, 10, 10, 10, 0.5, "note")
        };

    private static MatchFeaturesReport MinimalReport() =>
        new()
        {
            SchemaVersion = FeaturesPipeline.SchemaVersion,
            ConfigSchemaVersion = FeatureConfig.CurrentSchemaVersion,
            DemoJsonPath = "demo.json",
            MouseLogPath = "mouse.mll.gz",
            Display = DisplayProfile.Default,
            DisplaySource = "default",
            Series = new TickSeriesSummary(0, 100, 100, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 8),
            QualityFlags = Array.Empty<string>(),
            LimitationsNote = "test"
        };

    private static ViewAngleValidationReport PassedView() =>
        new(
            "test",
            0.0484,
            0.0484,
            100,
            100,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            1,
            new AxisAgreement(10, 10, 0.99, 0, 0.1, 1, 1),
            new AxisAgreement(10, 10, 0.92, 0, 0.1, 1, 1),
            0,
            new AxisAgreement(10, 10, 0.99, 0, 0.1, 1, 1),
            Array.Empty<LagScanPoint>(),
            0.95,
            0.5,
            true,
            "note");
}
