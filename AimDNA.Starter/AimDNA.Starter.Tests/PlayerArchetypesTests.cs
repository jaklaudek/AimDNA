using System.Text.Json;
using AimDNA.Starter;

namespace AimDNA.Starter.Tests;

public sealed class PlayerArchetypesTests
{
    private const string T = "Terrorist";
    private const string Ct = "CounterTerrorist";

    [Fact]
    public void Definitions_are_well_formed_and_every_rule_metric_resolves()
    {
        var defs = PlayerArchetypes.Definitions;
        Assert.Equal(10, defs.Count);
        Assert.Equal(defs.Count, defs.Select(d => d.Id).Distinct().Count());
        Assert.All(defs, d =>
        {
            Assert.False(string.IsNullOrWhiteSpace(d.Name));
            Assert.False(string.IsNullOrWhiteSpace(d.Description));
            Assert.Contains(d.Rules, r => r.Required);
            Assert.All(d.Rules, r =>
            {
                Assert.True(r.Weight > 0);
                Assert.False(string.IsNullOrWhiteSpace(r.Rationale));
            });
        });

        var assessment = Assess(Dims(), Role());
        Assert.Equal(defs.Count, assessment.Candidates.Count);
        Assert.All(assessment.Candidates, c => Assert.Equal(defs.Single(d => d.Id == c.Id).Rules.Count, c.Rules.Count));
    }

    [Fact]
    public void Entry_fragger_is_assigned_when_opening_rules_pass_and_confidence_is_high()
    {
        var role = Role(openingRate: 0.40, openingSuccess: 0.6, t: Side(firstContact: 20));
        var a = Assess(Dims(combat: 60), role);

        Assert.Equal("entry", a.Primary.Id);
        Assert.True(a.Primary.Eligible);
        Assert.Equal(1d, a.Primary.Score);
        Assert.Equal(1d, a.Primary.Coverage);
        Assert.Equal(1d, a.Primary.Confidence, 2);
        Assert.Equal("wysoka", a.Primary.ConfidenceLabel);
        Assert.Null(a.Secondary);
        Assert.Equal(PlayerArchetypes.Version, a.Version);
    }

    [Fact]
    public void Secondary_is_the_next_eligible_archetype_and_ties_follow_definition_order()
    {
        var role = Role(openingRate: 0.40, openingSuccess: 0.6, t: Side(firstContact: 20), awpRoundShare: 0.5, awpKillShare: 0.5, sniperShotShare: 0.2);
        var a = Assess(Dims(combat: 60), role);

        Assert.Equal("entry", a.Primary.Id);
        Assert.Equal("awper", a.Secondary?.Id);
        Assert.Equal(2, a.Candidates.Count(c => c.Eligible));
        Assert.All(a.Candidates.Where(c => c.Eligible), c => Assert.True(c.Score >= PlayerArchetypes.MinScore));
    }

    [Fact]
    public void Required_rule_blocks_an_archetype_even_when_the_other_rules_pass()
    {
        var a = Assess(Dims(psychomotor: 60, tactical: 80, combat: 80), Role());

        var aimer = a.Candidates.Single(c => c.Id == "aimer");
        Assert.False(aimer.Eligible);
        Assert.True(aimer.Score >= 0.5);
        Assert.Equal(PlayerArchetypes.BalancedId, a.Primary.Id);
    }

    [Fact]
    public void Score_below_the_minimum_keeps_an_archetype_out_even_when_the_required_rule_passes()
    {
        var role = Role(openingRate: 0.35, openingSuccess: 0.3, t: Side(firstContact: 40));
        var entry = Assess(Dims(), role).Candidates.Single(c => c.Id == "entry");

        Assert.True(entry.Rules.Single(r => r.Id == "opening-rate").Passed);
        Assert.False(entry.Eligible);
        Assert.Equal(0.375, entry.Score, 3);
    }

    [Fact]
    public void Trader_needs_trade_metrics_and_positions_and_reports_each_rule()
    {
        var role = Role(tradeKillShare: 0.35, tradeConversion: 0.5, openingRate: 0.15, t: Side(nearestMate: 10, mateSamples: 400));
        var a = Assess(Dims(), role);

        Assert.Equal("trader", a.Primary.Id);
        Assert.Equal("wysoka", a.Primary.ConfidenceLabel);
        Assert.All(a.Primary.Rules, r =>
        {
            Assert.True(r.Available);
            Assert.True(r.Passed);
            Assert.NotNull(r.Value);
        });
    }

    [Fact]
    public void Missing_trade_data_makes_the_required_rule_unavailable_and_the_archetype_ineligible()
    {
        var a = Assess(Dims(), Role(openingRate: 0.15, t: Side(nearestMate: 10, mateSamples: 400)));

        var trader = a.Candidates.Single(c => c.Id == "trader");
        var share = trader.Rules.Single(r => r.Id == "trade-share");
        Assert.False(share.Available);
        Assert.Null(share.Passed);
        Assert.Null(share.Value);
        Assert.False(trader.Eligible);
        Assert.Equal(1d, trader.Score);
        Assert.Equal(0.375, trader.Coverage, 3);
    }

    [Fact]
    public void Clutcher_uses_clutch_counts_and_the_stress_dimension()
    {
        var role = Role(clutchSituations: 4, clutchWins: 2, clutchWinRate: 0.5);
        var a = Assess(Dims(stressTilt: 70), role);

        Assert.Equal("clutcher", a.Primary.Id);
        Assert.Equal(1d, a.Primary.Score);
    }

    [Fact]
    public void Strategist_proxy_never_reaches_more_than_low_confidence()
    {
        var role = Role(grenadesPerRound: 2.5, openingRate: 0.1, kast: 0.8, t: Side(nearestMate: 12, mateSamples: 500));
        var a = Assess(Dims(strategic: 80), role);

        Assert.Equal("strategist", a.Primary.Id);
        Assert.True(a.Primary.Confidence >= PlayerArchetypes.HighConfidence);
        Assert.Equal("niska", a.Primary.ConfidenceLabel);
    }

    [Fact]
    public void Few_rounds_scale_confidence_down()
    {
        var full = Assess(Dims(combat: 60), Role(rounds: 20, openingRate: 0.40, openingSuccess: 0.6, t: Side(firstContact: 20)));
        var short8 = Assess(Dims(combat: 60), Role(rounds: 8, openingRate: 0.40, openingSuccess: 0.6, t: Side(firstContact: 20)));

        Assert.Equal("entry", short8.Primary.Id);
        Assert.Equal(full.Primary.Confidence * 0.5, short8.Primary.Confidence, 2);
        Assert.Equal("niska", short8.Primary.ConfidenceLabel);
        Assert.Contains(short8.Notes, n => n.Contains("8 rund"));
    }

    [Fact]
    public void Balanced_fallback_when_no_archetype_passes()
    {
        var a = Assess(Dims(), Role());

        Assert.Equal(PlayerArchetypes.BalancedId, a.Primary.Id);
        Assert.Equal("Zbalansowany gracz", a.Primary.Name);
        Assert.Null(a.Secondary);
        Assert.Empty(a.Primary.Rules);
        Assert.InRange(a.Primary.Confidence, 0d, 0.5);
        Assert.Equal(10, a.Candidates.Count);
        Assert.DoesNotContain(a.Candidates, c => c.Eligible);
    }

    [Fact]
    public void Without_role_metrics_only_dimension_rules_are_evaluated_and_the_note_says_so()
    {
        var a = Assess(Dims(psychomotor: 75, tactical: 70, combat: 60), role: null);

        Assert.Equal("aimer", a.Primary.Id);
        Assert.Equal(1d, a.Primary.Coverage);
        Assert.Equal(0.5, a.Primary.Confidence, 2);
        Assert.Equal("niska", a.Primary.ConfidenceLabel);
        Assert.Equal(0, a.RoundsAnalysed);
        Assert.Contains(a.Notes, n => n.Contains("Brak metryk ról"));
        var entry = a.Candidates.Single(c => c.Id == "entry");
        Assert.Equal(1d, entry.Rules.Where(r => r.Available).Sum(r => r.Weight));
        Assert.True(entry.Coverage < PlayerArchetypes.MinCoverage);
        Assert.False(entry.Eligible);
    }

    [Fact]
    public void Profile_json_carries_the_archetype_with_its_rule_justification()
    {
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
            Role = Role(openingRate: 0.40, openingSuccess: 0.6, t: Side(firstContact: 20))
        };

        var profile = PlayerProfileScorer.Score(report, FeatureConfig.Default);
        Assert.Equal("Agresywny entry fragger", profile.Archetype);
        Assert.NotNull(profile.Archetypes);

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(profile));
        var arch = doc.RootElement.GetProperty("Archetypes");
        Assert.Equal("archetypes-v1", arch.GetProperty("Version").GetString());
        var primary = arch.GetProperty("Primary");
        Assert.Equal("entry", primary.GetProperty("Id").GetString());
        Assert.Equal("wysoka", primary.GetProperty("ConfidenceLabel").GetString());
        var rule = primary.GetProperty("Rules")[0];
        foreach (var field in new[] { "Id", "Label", "Metric", "Comparison", "Threshold", "Value", "Passed", "Weight", "Required", "Rationale" })
        {
            Assert.True(rule.TryGetProperty(field, out _), field);
        }

        Assert.Equal("role.openingAttemptRate", rule.GetProperty("Metric").GetString());
        Assert.Equal(0.4, rule.GetProperty("Value").GetDouble(), 3);
        Assert.True(rule.GetProperty("Passed").GetBoolean());
        Assert.Equal(10, arch.GetProperty("Candidates").GetArrayLength());
        Assert.False(arch.TryGetProperty("PrimaryName", out _));
    }

    [Fact]
    public void Role_features_count_openings_trades_clutches_utility_and_weapons_from_a_synthetic_demo()
    {
        var role = RoleFeatureCalculator.Compute(SyntheticMatch())!;

        Assert.Equal(2, role.Rounds);
        Assert.Equal(2, role.RoundsT);
        Assert.Equal(5, role.Kills);
        Assert.Equal(0, role.Deaths);
        Assert.Equal(1, role.Assists);
        Assert.Equal(1d, role.KastRate);
        Assert.Equal(1d, role.SurvivalRate);

        Assert.Equal(1, role.Opening.OpeningKills);
        Assert.Equal(0, role.Opening.OpeningDeaths);
        Assert.Equal(0.5, role.Opening.AttemptRate, 3);
        Assert.Null(role.Opening.SuccessRate);

        Assert.Equal(1, role.Trades.TradeKills);
        Assert.Equal(0.2, role.Trades.TradeKillShare!.Value, 3);
        Assert.Equal(3, role.Trades.TeammateDeathsWhileAlive);
        Assert.Null(role.Trades.TradeConversionRate);

        Assert.Equal(1, role.Clutch.Situations);
        Assert.Equal(1, role.Clutch.Wins);
        Assert.Equal(3, role.Clutch.ClutchKills);
        Assert.Equal(3, role.Clutch.Rounds[0].EnemiesAlive);
        Assert.Null(role.Clutch.WinRate);

        Assert.Equal(2, role.Utility.FlashesThrown);
        Assert.Equal(4, role.Utility.GrenadesThrown);
        Assert.Equal(2d, role.Utility.GrenadesPerRound, 3);
        Assert.Equal(1d, role.Utility.FlashesPerRound, 3);
        Assert.Equal(1, role.Utility.EnemiesFlashed);
        Assert.Equal(1d, role.Utility.EnemyBlindSecondsPerRound, 3);
        Assert.Equal(1, role.Utility.TeammatesFlashed);
        Assert.Equal(1, role.Utility.FlashAssists);
        Assert.Equal(30, role.Utility.UtilityDamage);
        Assert.Equal(15d, role.Utility.UtilityDamagePerRound, 3);

        Assert.Equal(3, role.Weapons.AwpKills);
        Assert.Equal(0.6, role.Weapons.AwpKillShare!.Value, 3);
        Assert.Equal(1, role.Weapons.AwpRounds);
        Assert.Equal(0.5, role.Weapons.AwpRoundShare, 3);
        Assert.Equal(10, role.Weapons.AwpShots);
        Assert.Equal(40, role.Weapons.GunShots);
        Assert.Equal(0.25, role.Weapons.SniperShotShare!.Value, 3);

        Assert.Equal(11.719, role.T.MedianFirstContactSec!.Value, 2);
        Assert.Equal(0d, role.T.MedianPathBeforeContactM!.Value, 3);
        Assert.Equal(10d, role.T.MedianNearestMateDistM!.Value, 1);
        Assert.Equal(0d, role.T.LoneShare!.Value, 3);
        Assert.Null(role.Ct.MedianFirstContactSec);
    }

    [Fact]
    public void Role_features_are_absent_without_round_snapshots()
    {
        var demo = MatchFixture.Demo(new[] { MatchFixture.Frame(0, 0) }, 100);
        var inputs = MatchFixture.Inputs(demo, Array.Empty<MouseFrame>());

        Assert.Null(RoleFeatureCalculator.Compute(inputs));
    }

    [Fact]
    public void Death_of_the_local_player_counts_as_opening_death_and_a_traded_death()
    {
        var combat = new[]
        {
            Death(1500, 1, "p1", 4, "p4"),
            Death(1700, 4, "p4", 2, "p2"),
        };
        var demo = MatchFixture.Demo(
            Frames(), 6500,
            combat: combat,
            economy: new[] { Economy(1, 1000) },
            roundEnds: new[] { new Cs2RoundEndEvent(6000, 1, T, 8, 0, 3) });
        var role = RoleFeatureCalculator.Compute(MatchFixture.Inputs(demo, Array.Empty<MouseFrame>()))!;

        Assert.Equal(1, role.Rounds);
        Assert.Equal(1, role.Deaths);
        Assert.Equal(1, role.Opening.OpeningDeaths);
        Assert.Equal(0, role.Opening.OpeningKills);
        Assert.Equal(1, role.Trades.DeathsTraded);
        Assert.Equal(1d, role.KastRate);
        Assert.Equal(0d, role.SurvivalRate);
    }

    private static ArchetypeAssessment Assess(
        (ProfileDimensions Dimensions, IReadOnlyList<ProfileDimensionBreakdown> Breakdown) dims, RoleFeatures? role) =>
        PlayerArchetypes.Assess(dims.Dimensions, dims.Breakdown, MinimalReport(), role);

    private static (ProfileDimensions, IReadOnlyList<ProfileDimensionBreakdown>) Dims(
        double psychomotor = 50, double tactical = 50, double combat = 50, double stressTilt = 50, double strategic = 50)
    {
        ProfileDimensionBreakdown B(string key, double score) =>
            new(key, key, score, 1, 0, Array.Empty<ProfileComponentScore>());
        return (
            new ProfileDimensions(psychomotor, tactical, combat, stressTilt, strategic),
            new[]
            {
                B(PlayerProfileScorer.PsychomotorKey, psychomotor),
                B(PlayerProfileScorer.TacticalKey, tactical),
                B(PlayerProfileScorer.CombatKey, combat),
                B(PlayerProfileScorer.StressTiltKey, stressTilt),
                B(PlayerProfileScorer.StrategicKey, strategic)
            });
    }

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

    private static SideRoleStats Side(
        double? firstContact = null, double? path = null, double? nearestMate = null, double? lone = null, int mateSamples = 0,
        double? lateKills = null, int rounds = 10) =>
        new(rounds, 0, 0, firstContact, path, nearestMate, lone, mateSamples, lateKills);

    /// <summary>All-neutral role metrics (nothing passes any rule); each argument overrides one metric.</summary>
    private static RoleFeatures Role(
        int rounds = 20,
        double openingRate = 0.2,
        double? openingSuccess = null,
        double? tradeKillShare = null,
        double? tradeConversion = null,
        int clutchSituations = 0,
        int clutchWins = 0,
        double? clutchWinRate = null,
        double grenadesPerRound = 1.0,
        double awpRoundShare = 0,
        double? awpKillShare = null,
        double? sniperShotShare = null,
        double? kast = 0.6,
        SideRoleStats? t = null,
        SideRoleStats? ct = null) =>
        new(
            rounds, rounds / 2, rounds / 2, 10, 10, 2, 0.5, 0.5, kast, 0.4,
            new OpeningDuelFeatures(0, 0, (int)Math.Round(openingRate * rounds), openingRate, openingSuccess),
            new TradeFeatures(0, tradeKillShare, 0, tradeConversion, 0, null),
            new ClutchFeatures(clutchSituations, clutchWins, clutchWinRate, 0, Array.Empty<ClutchRound>()),
            new UtilityRoleFeatures(0, 0, 0, 0, 0, grenadesPerRound, 0.3, 0, 0, 0.5, 0, 0, 0, 0.02, 0, 3, 0, 0),
            new WeaponRoleFeatures(0, 0, sniperShotShare, 0, 0, awpKillShare, 0, awpRoundShare, 0),
            t ?? Side(),
            ct ?? Side(),
            "test");

    private static Cs2CombatEvent Death(
        int tick, int victimId, string victim, int attackerId, string attacker, string weapon = "weapon_ak47",
        int? assisterId = null, bool flashAssist = false) =>
        new("player_death", tick, attacker, null, victim, null, null, null, weapon, attackerId, victimId,
            AssisterName: assisterId.HasValue ? $"p{assisterId}" : null,
            AssisterUserId: assisterId,
            AssistedFlash: flashAssist ? true : null);

    private static Cs2CombatEvent Hurt(int tick, int victimId, int attackerId, string weapon, int damage) =>
        new("player_hurt", tick, $"p{attackerId}", null, $"p{victimId}", null, 0, damage, weapon, attackerId, victimId);

    private static Cs2EconomySnapshot Economy(int round, int tick) =>
        new(tick, round, new[]
        {
            new Cs2PlayerEconomy("p1", null, 1, T, 800, 1000),
            new Cs2PlayerEconomy("p2", null, 2, T, 800, 1000),
            new Cs2PlayerEconomy("p3", null, 3, T, 800, 1000),
            new Cs2PlayerEconomy("p4", null, 4, Ct, 800, 1000),
            new Cs2PlayerEconomy("p5", null, 5, Ct, 800, 1000),
            new Cs2PlayerEconomy("p6", null, 6, Ct, 800, 1000)
        });

    /// <summary>User 1 (local) and mates 2-3 at 10 m; enemies 4-6 far away. Everyone is static and alive.</summary>
    private static List<Cs2PlayerStateSample> Frames()
    {
        var frames = new List<Cs2PlayerStateSample>();
        for (var tick = 0; tick <= 12500; tick += 16)
        {
            for (var user = 1; user <= 6; user++)
            {
                var x = user == 1 ? 0 : user <= 3 ? 394 : 2000;
                frames.Add(MatchFixture.Frame(tick, 0, userId: user, x: x, y: 0, team: user <= 3 ? "T" : "CT"));
            }
        }

        return frames;
    }

    private static MatchInputs SyntheticMatch()
    {
        var fires = new List<Cs2WeaponFireEvent>
        {
            new(1100, "p1", null, "weapon_flashbang", 1),
            new(1200, "p1", null, "weapon_flashbang", 1),
            new(1300, "p1", null, "weapon_smokegrenade", 1),
            new(1400, "p1", null, "weapon_hegrenade", 1),
            new(1100, "p2", null, "weapon_flashbang", 2),
        };
        for (var i = 0; i < 30; i++)
        {
            fires.Add(new Cs2WeaponFireEvent(2000 + i * 8, "p1", null, "weapon_ak47", 1));
        }

        for (var i = 0; i < 10; i++)
        {
            fires.Add(new Cs2WeaponFireEvent(7900 + i * 4, "p1", null, "weapon_awp", 1));
        }

        var combat = new List<Cs2CombatEvent>
        {
            Death(1500, 4, "p4", 1, "p1"),
            Hurt(1550, 6, 1, "weapon_hegrenade", 30),
            Death(1600, 6, "p6", 3, "p3", assisterId: 1, flashAssist: true),
            Death(1800, 2, "p2", 5, "p5"),
            Death(1900, 5, "p5", 1, "p1"),
            Death(7200, 2, "p2", 4, "p4"),
            Death(7300, 3, "p3", 5, "p5"),
            Death(8000, 4, "p4", 1, "p1", "weapon_awp"),
            Death(8100, 5, "p5", 1, "p1", "weapon_awp"),
            Death(8200, 6, "p6", 1, "p1", "weapon_awp"),
        };

        var utility = new[]
        {
            new Cs2UtilityEvent("flash_effect", 1250, "p1", null, "p4", null, "weapon_flashbang", null, 2.0, 1, 4),
            new Cs2UtilityEvent("flash_effect", 1250, "p1", null, "p2", null, "weapon_flashbang", null, 1.0, 1, 2),
        };

        var demo = MatchFixture.Demo(
            Frames(), 12500,
            fires: fires,
            combat: combat,
            economy: new[] { Economy(1, 1000), Economy(2, 7000) },
            roundEnds: new[]
            {
                new Cs2RoundEndEvent(6000, 1, T, 8, 0, 2),
                new Cs2RoundEndEvent(12000, 2, T, 8, 0, 1)
            },
            utility: utility);
        return MatchFixture.Inputs(demo, Array.Empty<MouseFrame>());
    }
}
