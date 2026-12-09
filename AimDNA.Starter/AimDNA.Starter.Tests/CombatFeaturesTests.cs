namespace AimDNA.Starter.Tests;

public sealed class CombatFeaturesTests
{
    private const int EndTick = 4000;

    private static Cs2WeaponFireEvent Fire(int tick, string weapon, int userId = MatchFixture.LocalUserId) =>
        new(tick, $"p{userId}", null, weapon, userId);

    private static Cs2CombatEvent Hurt(int tick, string weapon, int hitGroup, int damage, int victim = 2, int attacker = MatchFixture.LocalUserId) =>
        new("player_hurt", tick, $"p{attacker}", null, $"p{victim}", null, hitGroup, damage, weapon, attacker, victim);

    private static Cs2CombatEvent Kill(int tick, string weapon, bool headshot, int victim = 2) =>
        new("player_death", tick, "p1", null, $"p{victim}", null, headshot ? 1 : 0, null, weapon, MatchFixture.LocalUserId, victim);

    private static FovOnset Onset(
        MatchInputs inputs,
        int tick,
        int enemy,
        int? lastVisible = null,
        double angle = 2,
        double yaw = 1,
        double pitch = 1,
        double px = 0,
        double py = 0) =>
        new(tick, tick, inputs.Sync.MsAtTick(tick), enemy, null, $"p{enemy}", inputs.RoundIndexAt(tick), "spotted", tick, 0,
            lastVisible, false, "weapon_ak47", 500, angle, yaw, pitch, px, py);

    private static FovOnsetResult Fov(params FovOnset[] onsets) =>
        new(onsets, new FovOnsetComparison("test", 106.26, 73.74, "demo", onsets.Length, onsets.Length, 0, onsets.Length, 0, 0, null, null, null));

    /// <summary>Local frames every tick; speed(t) is the horizontal speed, ticks where it returns null have no frame.</summary>
    private static MatchInputs Inputs(
        Func<int, double?> speed,
        IReadOnlyList<Cs2WeaponFireEvent>? fires = null,
        IReadOnlyList<Cs2CombatEvent>? combat = null)
    {
        var frames = new List<Cs2PlayerStateSample>();
        for (var t = 0; t <= EndTick; t++)
        {
            if (speed(t) is double v)
            {
                frames.Add(MatchFixture.Frame(t, 0) with { VelocityX = v, VelocityY = 0 });
            }
        }

        var demo = MatchFixture.Demo(frames, EndTick, new[] { 0, 2000 }, fires, combat);
        return MatchFixture.Inputs(demo, Array.Empty<MouseFrame>());
    }

    [Fact]
    public void Accuracy_counts_local_gun_hits_per_weapon_and_round()
    {
        var fires = new[]
        {
            Fire(100, "weapon_ak47"), Fire(200, "weapon_ak47"), Fire(300, "weapon_ak47"),
            Fire(2100, "weapon_deagle"),
            Fire(2200, "weapon_knife"),
            Fire(2300, "weapon_ak47", userId: 3),
        };
        var combat = new[]
        {
            Hurt(100, "ak47", 1, 100), Kill(100, "ak47", headshot: true),
            Hurt(200, "ak47", 2, 27, victim: 3),
            Hurt(2100, "deagle", 1, 50),
            Hurt(2150, "hegrenade", 0, 40),
            Hurt(2200, "knife", 0, 34),
            Hurt(2250, "ak47", 1, 100, victim: MatchFixture.LocalUserId),
            Hurt(2300, "ak47", 1, 100, victim: 2, attacker: 3),
        };
        var inputs = Inputs(_ => 0, fires, combat);

        var set = CombatFeatures.Compute(inputs, FeatureConfig.Default, fov: null);

        var all = set.Overall;
        Assert.Equal((4, 3, 2, 1, 1), (all.Shots, all.Hits, all.HeadshotHits, all.Kills, all.HeadshotKills));
        Assert.Equal(177, all.Damage);
        Assert.Equal(0.75, all.Accuracy);
        Assert.Equal(0.6667, all.HeadshotHitShare);

        var ak = Assert.Single(set.ByWeapon, w => w.Key == "weapon_ak47");
        Assert.Equal((3, 2, 1), (ak.Shots, ak.Hits, ak.Kills));
        var deagle = Assert.Single(set.ByWeapon, w => w.Key == "weapon_deagle");
        Assert.Equal((1, 1, 1.0), (deagle.Shots, deagle.Hits, deagle.Accuracy!.Value));
        Assert.DoesNotContain(set.ByWeapon, w => w.Key.Contains("knife"));

        Assert.Equal(new[] { "round_1", "round_2" }, set.ByRound.Select(r => r.Key));
        Assert.Equal((3, 2), (set.ByRound[0].Shots, set.ByRound[0].Hits));
        Assert.Equal((1, 1), (set.ByRound[1].Shots, set.ByRound[1].Hits));
        Assert.Null(set.Ttk);
        Assert.Null(set.CrosshairPlacement);
    }

    [Fact]
    public void Counter_strafe_separates_still_first_and_after_moving_shots()
    {
        double? Speed(int t) => t switch
        {
            <= 990 => 200,
            <= 1400 => 0,
            <= 1600 => 150,
            >= 2900 and <= 3100 => null,
            _ => 0,
        };
        var shots = new[]
        {
            Fire(1000, "weapon_ak47"), // stopped after running: counter-strafe
            Fire(1005, "weapon_ak47"), // spray follow-up, not a first shot
            Fire(1500, "weapon_ak47"), // shooting while moving
            Fire(1800, "weapon_ak47"), // standing still the whole time
            Fire(3000, "weapon_ak47"), // no velocity frames
        };
        var inputs = Inputs(Speed, shots);

        var cs = CombatFeatures.CounterStrafe(inputs, shots, CounterStrafeThresholds.Default);

        Assert.Equal(5, cs.GunShots);
        Assert.Equal(1, cs.ShotsWithoutVelocity);
        Assert.Equal(3, cs.GunShotsStill);
        Assert.Equal(0.75, cs.StillShotRate);
        Assert.Equal((3, 2), (cs.FirstShots, cs.FirstShotsStill));
        Assert.Equal(0.6667, cs.FirstShotStillRate);
        Assert.Equal((2, 1), (cs.FirstShotsAfterMoving, cs.CounterStrafes));
        Assert.Equal(0.5, cs.CounterStrafeRate);
        Assert.Equal(0d, cs.MedianSpeedAtFirstShot);

        var ls = cs.LeetifyStyle!;
        Assert.Equal((2, 1, 1, 1), (ls.EligibleShots, ls.GoodShots, ls.AccurateShots, ls.StrictShots));
        Assert.Equal(0.5, ls.GoodRatio);
    }

    [Fact]
    public void Counter_strafe_leetify_style_is_weapon_relative_and_looser_than_the_strict_definition()
    {
        // AK-47 (max 215): good ≤ 0.6 × 215 = 129 u/s, accurate ≤ 0.34 × 215 = 73 u/s, strict ≤ 5 u/s; running = > 107 u/s.
        double? Speed(int t) => t switch
        {
            <= 990 => 200,
            <= 1010 => 100, // still decelerating at the first shot
            <= 1490 => 200,
            <= 1510 => 60, // below the accuracy limit but not stopped
            <= 1990 => 200,
            <= 2010 => 140, // too fast for a counter-strafe
            <= 2490 => 200,
            <= 2510 => 0, // fully stopped; same speed on a SSG 08 shot below
            _ => 0,
        };
        var shots = new[]
        {
            Fire(1000, "weapon_ak47"),
            Fire(1500, "weapon_ak47"),
            Fire(2000, "weapon_ak47"),
            Fire(2500, "weapon_ak47"),
            Fire(3000, "weapon_ak47"), // standing still before: not a counter-strafe candidate
        };
        var inputs = Inputs(Speed, shots);

        var ls = CombatFeatures.CounterStrafe(inputs, shots, CounterStrafeThresholds.Default).LeetifyStyle!;

        Assert.Equal(4, ls.EligibleShots);
        Assert.Equal(3, ls.GoodShots);
        Assert.Equal(0.75, ls.GoodRatio);
        Assert.Equal(2, ls.AccurateShots);
        Assert.Equal(1, ls.StrictShots);
        Assert.Equal(0.25, ls.StrictRatio);
    }

    [Fact]
    public void Counter_strafe_leetify_thresholds_scale_with_the_weapon_max_speed()
    {
        // Running at 130 then 89 u/s: the same speeds are judged against each weapon's own maximum.
        double? Speed(int t) => t <= 990 ? 130 : 89;
        var ak = new[] { Fire(1000, "weapon_ak47") }; // max 215: running > 107.5, good ≤ 107.5, accurate ≤ 73
        var negev = new[] { Fire(1000, "weapon_negev") }; // max 150: running > 75, good ≤ 75

        var akStyle = CombatFeatures.CounterStrafe(Inputs(Speed, ak), ak, CounterStrafeThresholds.Default).LeetifyStyle!;
        var negevStyle = CombatFeatures.CounterStrafe(Inputs(Speed, negev), negev, CounterStrafeThresholds.Default).LeetifyStyle!;

        Assert.Equal((1, 1), (akStyle.EligibleShots, akStyle.GoodShots));
        Assert.Equal((1, 0), (negevStyle.EligibleShots, negevStyle.GoodShots));
        Assert.Equal(0, akStyle.AccurateShots);
        Assert.Equal(215d, WeaponClassifier.GetMaxSpeedUnitsPerSecond("weapon_ak47"));
        Assert.Equal(150d, WeaponClassifier.GetMaxSpeedUnitsPerSecond("negev"));
        Assert.Equal(WeaponClassifier.DefaultMaxSpeedUnitsPerSecond, WeaponClassifier.GetMaxSpeedUnitsPerSecond("weapon_unknown_x"));
    }

    [Fact]
    public void Ttk_links_kill_to_latest_onset_of_the_victim_within_limit()
    {
        var kills = new[] { Kill(640, "ak47", headshot: true, victim: 2), Kill(1400, "awp", headshot: false, victim: 3) };
        var inputs = Inputs(t => t >= 600 ? 3 : 250, combat: kills);
        var fov = Fov(Onset(inputs, 100, 2), Onset(inputs, 500, 2), Onset(inputs, 600, 3), Onset(inputs, 700, 2));

        var ttk = CombatFeatures.Ttk(inputs, kills, fov, new TtkConfig());

        Assert.Equal((2, 1), (ttk.Kills, ttk.KillsWithOnset));
        var first = ttk.KillList[0];
        Assert.Equal(500, first.OnsetTick);
        Assert.Equal(140 * 1000d / MatchFixture.TickRate, first.TtkMs!.Value, 6);
        Assert.True(first.Headshot);
        Assert.Equal("weapon_ak47", first.Weapon);
        Assert.Equal(1, first.RoundIndex);
        Assert.Equal(3d, first.SpeedAtLastShot);

        var second = ttk.KillList[1];
        Assert.Null(second.OnsetTick);
        Assert.Null(second.TtkMs);
        Assert.Equal("weapon_awp", second.Weapon);
        Assert.Equal(first.TtkMs, ttk.MedianTtkMs);
    }

    [Fact]
    public void Engagement_openings_skip_respots_and_follow_ups()
    {
        var inputs = Inputs(_ => 0);
        var rt = new RtConfig { EngagementWindowMs = 1000, RespotMergeMs = 2000 };
        int T(double ms) => (int)MatchFixture.TickAtMs(ms);
        var open1 = Onset(inputs, T(1000), 2);
        var followUp = Onset(inputs, T(1500), 3);
        var respot = Onset(inputs, T(4000), 2, lastVisible: T(3000));
        var open2 = Onset(inputs, T(8000), 3, lastVisible: T(3000));

        var openings = CombatFeatures.EngagementOpenings(new[] { open2, respot, followUp, open1 }, inputs, rt);

        Assert.Equal(new[] { open1, open2 }, openings);
    }

    [Fact]
    public void Crosshair_placement_summarises_opening_offsets()
    {
        var inputs = Inputs(_ => 0);
        var openings = new[]
        {
            Onset(inputs, 100, 2, angle: 1, yaw: -1, pitch: 0.5, px: 3, py: 4),
            Onset(inputs, 200, 3, angle: 3, yaw: 3, pitch: -0.2, px: 30, py: 40),
            Onset(inputs, 300, 4, angle: 10, yaw: -8, pitch: 6, px: 300, py: 400),
        };

        var p = CombatFeatures.CrosshairPlacement(openings);

        Assert.Equal(3, p.Engagements);
        Assert.Equal(3d, p.MedianAngleDeg);
        Assert.Equal(4.667, p.MeanAngleDeg);
        Assert.Equal(3d, p.MedianAbsYawDeg);
        Assert.Equal(0.5, p.MedianAbsPitchDeg);
        Assert.Equal(50d, p.MedianOffsetPx);
        Assert.Equal(0.6667, p.ShareWithin5Deg);
        Assert.Null(CombatFeatures.CrosshairPlacement(Array.Empty<FovOnset>()).MedianAngleDeg);
    }
}
