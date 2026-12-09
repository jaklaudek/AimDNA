using AimDNA.Ingest;
using AimDNA.Starter.Web;
using Xunit;

namespace AimDNA.Starter.Tests;

/// <summary>Peak Stress, killfeed najlepszej akcji, clutche i mini-heatmapa z dema.</summary>
public sealed class MatchMomentsTests
{
    private const ulong Me = 1, Mate = 2, E1 = 3, E2 = 4, E3 = 5;

    private static ParsedEconomySnapshotJson Snapshot(int round, int tick) => new()
    {
        RoundIndex = round,
        Tick = tick,
        PlayerEconomy = new()
        {
            new() { SteamId = Me, UserId = 11, Team = "CounterTerrorist" },
            new() { SteamId = Mate, UserId = 12, Team = "CounterTerrorist" },
            new() { SteamId = E1, UserId = 13, Team = "Terrorist" },
            new() { SteamId = E2, UserId = 14, Team = "Terrorist" },
            new() { SteamId = E3, UserId = 15, Team = "Terrorist" },
        },
    };

    private static ParsedCombatJson Death(int tick, ulong attacker, int attackerUser, ulong victim, int victimUser, bool hs = false) => new()
    {
        EventType = "player_death",
        Tick = tick,
        AttackerSteamId = attacker,
        AttackerUserId = attackerUser,
        AttackerName = "P" + attacker,
        VictimSteamId = victim,
        VictimUserId = victimUser,
        VictimName = "P" + victim,
        Weapon = "ak47",
        IsHeadshot = hs,
        AttackerX = 0,
        AttackerY = 0,
    };

    private static ParsedDemoMinimalJson Demo() => new()
    {
        TickRate = 64,
        EconomySnapshots = new() { Snapshot(1, 0), Snapshot(2, 10_000) },
        RoundEndEvents = new()
        {
            new() { RoundIndex = 1, Tick = 5_000, Winner = "CounterTerrorist" },
            new() { RoundIndex = 2, Tick = 15_000, Winner = "Terrorist" },
        },
        CombatEvents = new()
        {
            // Runda 1: kolega ginie (1v3), potem gracz robi trzy zabójstwa → wygrany clutch 1v3, ace-like.
            Death(640, E1, 13, Mate, 12),
            new() { EventType = "player_hurt", Tick = 700, AttackerSteamId = E1, AttackerUserId = 13, VictimSteamId = Me, VictimUserId = 11, Damage = 73 },
            Death(1280, Me, 11, E1, 13, hs: true),
            Death(1344, Me, 11, E2, 14, hs: true),
            Death(1408, Me, 11, E3, 15),
            // Runda 2: jedno zabójstwo i śmierć.
            Death(10_640, Me, 11, E1, 13),
            Death(10_700, E2, 14, Me, 11),
        },
    };

    [Fact]
    public void Clutch_DetectedWithEnemiesAndResult()
    {
        var m = MatchMomentsService.Compute(Demo(), Me);
        var c = Assert.Single(m.Clutches);
        Assert.Equal(1, c.Round);
        Assert.Equal(3, c.Enemies);
        Assert.True(c.Won);
        Assert.Equal(3, c.Kills);
    }

    [Fact]
    public void BestPlay_IsRoundWithMostKills_InKillfeedOrder()
    {
        var m = MatchMomentsService.Compute(Demo(), Me, w => "ic-w-" + w);
        var bp = Assert.IsType<BestPlayDto>(m.BestPlay);
        Assert.Equal(1, bp.Round);
        Assert.Equal(3, bp.Kills);
        Assert.Equal(2, bp.Headshots);
        Assert.Equal(new[] { "P3", "P4", "P5" }, bp.Feed.Select(k => k.Victim));
        Assert.All(bp.Feed, k => Assert.Equal("ic-w-ak47", k.WeaponIcon));
        Assert.Equal("CT", bp.Feed[0].AttackerSide);
        Assert.Equal("T", bp.Feed[0].VictimSide);
    }

    /// <summary>Ślad myszy: drobne drgania przez cały mecz i wyraźny skok drżenia w rundzie 1 (ticki 720–760).</summary>
    private static ReplayTrack Track(bool burst = true)
    {
        var t = new ReplayTrack();
        var rnd = new Random(7);
        for (var tick = 0; tick <= 15_000; tick += 4)
        {
            var amp = burst && tick is >= 720 and <= 760 ? 80 : 3;
            t.Tick.Add(tick);
            t.X.Add(0); t.Y.Add(0); t.Z.Add(0); t.Yaw.Add(0); t.Pitch.Add(0);
            t.MouseYaw.Add(rnd.Next(-amp, amp + 1));
            t.MousePitch.Add(rnd.Next(-amp, amp + 1));
            t.Clicks.Add(0);
            t.Alive.Add(1);
        }

        return t;
    }

    [Fact]
    public void PeakStress_FromTremorSpike_WithRoundContext()
    {
        var m = MatchMomentsService.Compute(Demo(), Me, track: Track());
        var ps = Assert.IsType<PeakStressDto>(m.PeakStress);
        Assert.Equal(1, ps.Round);
        Assert.InRange(ps.T, 11.2, 12.5); // 720–760 tick przy 64 tickach/s + okno 0,5 s
        Assert.True(ps.Ratio >= MatchMomentsService.StressRatioThreshold);
        Assert.Equal(3, ps.Enemies);
        Assert.Equal(0, ps.Mates);
        Assert.Equal(27, ps.Hp);
        Assert.Single(m.RoundStress);
    }

    [Fact]
    public void PeakStress_NoneWithoutSpikeOrWithoutMouseLog()
    {
        Assert.Null(MatchMomentsService.Compute(Demo(), Me).PeakStress);
        Assert.Empty(MatchMomentsService.Compute(Demo(), Me, track: Track(burst: false)).RoundStress);
    }

    [Fact]
    public void MiniHeat_ProjectsToRadarAndCaps()
    {
        var map = new MapAssetDto("de_test", "Test", null, "r.png", null, null, -1024, 1024, 2);
        var points = MatchMomentsService.MiniHeat(Demo(), Me, map, max: 3);
        Assert.Equal(3, points.Count);
        Assert.All(points, p => Assert.Equal((512, 512), (p.X, p.Y)));
    }
}
