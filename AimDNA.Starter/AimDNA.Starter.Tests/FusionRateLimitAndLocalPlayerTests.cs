using System.Diagnostics;
using System.Text.Json;
using AimDNA.Starter;
using Xunit;

namespace AimDNA.Starter.Tests;

public class FusionRateLimitAndLocalPlayerTests : IDisposable
{
    private const ulong LocalSteamId = 76561198000000001UL;
    private const ulong OtherHumanSteamId = 76561198000000002UL;
    private const double TickRate = 64d;
    private static readonly long Freq = Stopwatch.Frequency;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mysz-tests-" + Guid.NewGuid().ToString("N"));

    public FusionRateLimitAndLocalPlayerTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* temp cleanup */ }
    }

    [Theory]
    // USP cycle 0.17 s → ceil(10.88)+1 = 12 ticks; half tick = 7.8 ms.
    [InlineData(874, 863, "weapon_usp_silencer", -23.3, true)]
    [InlineData(875, 863, "weapon_usp_silencer", -23.3, true)]
    [InlineData(876, 863, "weapon_usp_silencer", -23.3, false)]
    [InlineData(874, 863, "weapon_usp_silencer", -5.0, false)]
    [InlineData(874, 863, "weapon_usp_silencer", 12.0, false)]
    [InlineData(874, null, "weapon_usp_silencer", -23.3, false)]
    [InlineData(874, 863, "weapon_unknown", -23.3, false)]
    [InlineData(874, 863, "weapon_usp_silencer", null, false)]
    // AWP bolt: 1.463 s → 95 ticks.
    [InlineData(1094, 1000, "weapon_awp", -40.0, true)]
    [InlineData(1200, 1000, "weapon_awp", -40.0, false)]
    internal void IsRateLimitedPull_RequiresCycleLimitedSpacingAndEarlyClick(
        int tick, int? previousTick, string weapon, double? residualMs, bool expected)
        => Assert.Equal(expected, Cs2FusionService.IsRateLimitedPull(tick, previousTick, weapon, residualMs, TickRate));

    [Fact]
    public void CycleTable_KnowsGunsAndIgnoresUnknown()
    {
        Assert.Equal(0.17, WeaponClassifier.GetCycleTimeSeconds("weapon_usp_silencer"));
        Assert.Equal(0.15, WeaponClassifier.GetCycleTimeSeconds("glock"));
        Assert.Null(WeaponClassifier.GetCycleTimeSeconds("weapon_knife"));
        Assert.Null(WeaponClassifier.GetCycleTimeSeconds(null));
    }

    [Fact]
    public async Task Fuse_MarksCycleLimitedSpamAndKeepsItOutOfGates()
    {
        // Clean glock taps, then spam at the 0.15 s cycle limit (10 ticks) whose clicks arrive
        // 15–35 ms before the shot the server could fire.
        var tapTicks = new[] { 300, 360, 430, 520, 600, 700, 800 };
        var tapJitterMs = new[] { 1.0, -1.0, 0.5, 2.0, -1.5, 1.0, 0.0 };
        var spam = new (int Tick, double ClickMs)[] { (810, -15), (820, -25), (830, -35) };
        var fires = tapTicks.Concat(spam.Select(s => s.Tick))
            .Select(t => new Cs2WeaponFireEvent(t, "me", LocalSteamId, "weapon_glock", UserId: 0))
            .ToList();

        var mousePath = WriteMouseLog(qpcAtTick =>
            tapTicks.Select((t, i) => qpcAtTick(t) + MsToQpc(tapJitterMs[i]))
                .Concat(spam.Select(s => qpcAtTick(s.Tick) + MsToQpc(s.ClickMs)))
                .ToList());
        var demoPath = WriteParsedDemo(fires, LocalPlayers());

        var result = await new Cs2FusionService().FuseAsync(demoPath, mousePath, null, LocalSteamId);

        Assert.Equal(3, result.RateLimitedPullCount);
        Assert.Equal(spam.Select(s => s.Tick), result.Pairs.Where(p => p.MatchStatus == "rate_limited").Select(p => p.Tick));
        Assert.Equal(tapTicks.Length, result.MatchedPairCount);
        Assert.Equal(tapTicks.Length + spam.Length, result.TriggerPullCount);
        Assert.Equal(100d, result.MatchCoveragePercent);
        Assert.Equal(tapTicks.Length, result.SyncReport!.MatchedPairCount);
        Assert.True(result.SyncReport.P95AbsResidualMs < 5d, $"P95={result.SyncReport.P95AbsResidualMs}");
        Assert.True(result.SyncPassed, result.SyncReport.FailureReason);
    }

    [Fact]
    public void ResolveLocalPlayer_AutoPicksClickMatchedShooterOverBusierBot()
    {
        var (parsed, clicks) = BuildTwoShooterDemo();

        var (player, check) = Cs2FusionService.ResolveLocalPlayer(parsed, null, 0, clicks, Freq, TickRate, 0);

        Assert.Equal(0, player.UserId);
        Assert.Equal(LocalSteamId, player.SteamId);
        Assert.Equal("click_match_auto", check.SelectionSource);
        Assert.True(check.Agrees);
        Assert.Null(check.Warning);
        var bot = check.Candidates.Single(c => c.Player.UserId == 5);
        Assert.True(bot.GunFireCount > check.Candidates.Single(c => c.Player.UserId == 0).GunFireCount);
    }

    [Fact]
    public void ResolveLocalPlayer_ConfiguredSteamIdWinsButMismatchIsReported()
    {
        var (parsed, clicks) = BuildTwoShooterDemo(withOtherHuman: true);

        var (player, check) = Cs2FusionService.ResolveLocalPlayer(parsed, OtherHumanSteamId, 0, clicks, Freq, TickRate, 0);

        Assert.Equal(7, player.UserId);
        Assert.Equal("configured_steam_id", check.SelectionSource);
        Assert.Equal(0, check.BestMatchUserId);
        Assert.False(check.Agrees);
        Assert.Contains("Niezgodność", check.Warning);
    }

    [Fact]
    public void ResolveLocalPlayer_FallsBackWhenConfiguredSteamIdDoesNotShoot()
    {
        var (parsed, clicks) = BuildTwoShooterDemo();

        var (player, check) = Cs2FusionService.ResolveLocalPlayer(parsed, 76561198999999999UL, 0, clicks, Freq, TickRate, 0);

        Assert.Equal(0, player.UserId);
        Assert.Equal("click_match_fallback_steam_id_not_found", check.SelectionSource);
        Assert.True(check.Agrees);
        Assert.NotNull(check.Warning);
    }

    [Fact]
    public void FindSpottedOnsets_UsesUserIdsSoBotsCount()
    {
        var samples = new List<Cs2PlayerStateSample>
        {
            Sample(10, userIds: []),
            Sample(20, userIds: [3]),
            Sample(30, userIds: [3, 8]),
            Sample(40, userIds: [8])
        };

        var onsets = ReactionTimeCalculator.FindSpottedOnsets(
            samples,
            steamIdByUserId: new Dictionary<int, ulong> { [8] = OtherHumanSteamId });

        Assert.Equal(2, onsets.Count);
        Assert.Equal((20, (int?)3, (ulong?)null), (onsets[0].Tick, onsets[0].EnemyUserId, onsets[0].EnemySteamId));
        Assert.Equal((30, (int?)8, (ulong?)OtherHumanSteamId), (onsets[1].Tick, onsets[1].EnemyUserId, onsets[1].EnemySteamId));
    }

    [Fact]
    public void ComputeRt_TagsRateLimitedClickInsteadOfAcceptingIt()
    {
        var onsets = new List<SpottedOnsetTimed>
        {
            new(OnsetTick: 100, EnemySteamId: null, OnsetTimeMs: 1000, EnemyUserId: 3),
            new(OnsetTick: 200, EnemySteamId: null, OnsetTimeMs: 2000, EnemyUserId: 4)
        };
        var clicks = new List<double> { 1250, 2300 };

        var result = ReactionTimeCalculator.Compute(onsets, clicks, rateLimitedClickTimesMs: new HashSet<double> { 2300 });

        Assert.Equal(1, result.AcceptedCount);
        Assert.Equal(1, result.RateLimitedCount);
        Assert.Equal(250d, result.MeanAcceptedReactionTimeMs);
        Assert.Equal("rate_limited", result.Samples.Single(s => s.EnemyUserId == 4).Disposition);
    }

    /// <summary>
    /// Local human (UserId 0) taps 8 times with a click each; bot (UserId 5, no SteamID) sprays
    /// more pulls at unrelated ticks. Optionally a second human (UserId 7) shoots at other ticks.
    /// </summary>
    private static (Cs2DemoParseResult Parsed, List<long> Clicks) BuildTwoShooterDemo(bool withOtherHuman = false)
    {
        var localTicks = new[] { 300, 360, 430, 520, 600, 700, 820, 950 };
        var botTicks = new[] { 150, 250, 333, 457, 555, 666, 777, 888, 999, 1111, 1222, 1333 };
        var otherTicks = new[] { 210, 410, 640, 905, 1180 };
        var fires = localTicks.Select(t => new Cs2WeaponFireEvent(t, "me", LocalSteamId, "weapon_glock", UserId: 0))
            .Concat(botTicks.Select(t => new Cs2WeaponFireEvent(t, "Bot", null, "weapon_deagle", UserId: 5)))
            .ToList();
        var players = LocalPlayers().Append(new Cs2DemoPlayer("Bot", null, 5, "Terrorist", 6, true)).ToList();
        if (withOtherHuman)
        {
            fires.AddRange(otherTicks.Select(t => new Cs2WeaponFireEvent(t, "other", OtherHumanSteamId, "weapon_p250", UserId: 7)));
            players.Add(new Cs2DemoPlayer("other", OtherHumanSteamId, 7, "Terrorist", 8, false));
        }

        var baseQpc = 50 * Freq;
        var jitterMs = new[] { 1.0, -2.0, 0.5, 3.0, -1.5, 2.0, -0.5, 1.0 };
        var clicks = localTicks
            .Select((t, i) => baseQpc + (long)Math.Round(t * Freq / TickRate) + MsToQpc(jitterMs[i]))
            .ToList();
        return (BuildParsed(fires.OrderBy(f => f.Tick).ToList(), players), clicks);
    }

    private static IEnumerable<Cs2DemoPlayer> LocalPlayers() =>
        new[] { new Cs2DemoPlayer("me", LocalSteamId, 0, "CounterTerrorist", 1, false) };

    private static Cs2PlayerStateSample Sample(int tick, int[] userIds) =>
        new(
            Tick: tick,
            PlayerName: "me",
            SteamId: LocalSteamId,
            X: 0,
            Y: 0,
            Z: 0,
            Pitch: 0,
            Yaw: 0,
            VelocityX: 0,
            VelocityY: 0,
            IsDucking: false,
            IsWalking: false,
            SpottedEnemySteamIds: Array.Empty<ulong>(),
            HasSpottedAnyEnemy: userIds.Length > 0,
            UserId: 0,
            SpottedEnemyUserIds: userIds);

    private static long MsToQpc(double ms) => (long)Math.Round(ms * Freq / 1000d);

    private string WriteMouseLog(Func<Func<int, long>, List<long>> clicksFor)
    {
        var baseQpc = Stopwatch.GetTimestamp() + 10 * Freq;
        long QpcAtTick(int tick) => baseQpc + (long)Math.Round(tick * Freq / TickRate);

        using var writer = new MouseLogWriter(_dir);
        writer.StartSession("{\"Test\":true}");
        foreach (var qpc in clicksFor(QpcAtTick).OrderBy(q => q))
        {
            writer.TryWrite(new MouseSample { Qpc = qpc, ButtonFlags = RawInputInterop.RI_MOUSE_LEFT_BUTTON_DOWN, BatchSize = 1 });
            writer.TryWrite(new MouseSample { Qpc = qpc + Freq / 50, ButtonFlags = RawInputInterop.RI_MOUSE_LEFT_BUTTON_UP, BatchSize = 1 });
        }

        writer.StopSession();
        return Directory.GetFiles(_dir, "mouse_log_*.mll.gz").Single();
    }

    private string WriteParsedDemo(IReadOnlyList<Cs2WeaponFireEvent> fires, IEnumerable<Cs2DemoPlayer> players)
    {
        var path = Path.Combine(_dir, "cs2_demo_parsed_synthetic.json");
        File.WriteAllText(path, JsonSerializer.Serialize(BuildParsed(fires, players.ToList())));
        return path;
    }

    private static Cs2DemoParseResult BuildParsed(IReadOnlyList<Cs2WeaponFireEvent> fires, IReadOnlyList<Cs2DemoPlayer> players) =>
        new(
            DemoPath: "synthetic.dem",
            ParsedAtUtc: DateTimeOffset.UtcNow,
            DemoVersionName: null,
            MapName: "de_test",
            ServerName: null,
            ClientName: null,
            TickCount: 2000,
            PlaybackTicks: 2000,
            PlaybackTimeSeconds: 2000 / TickRate,
            IsTvRecording: null,
            Players: players,
            RoundStartTicks: new[] { 0 },
            WeaponFireEvents: fires,
            PlayerStateSamples: Array.Empty<Cs2PlayerStateSample>(),
            CombatEvents: Array.Empty<Cs2CombatEvent>(),
            LocalPlayerHints: Array.Empty<Cs2LocalPlayerHint>(),
            UtilityEvents: Array.Empty<Cs2UtilityEvent>(),
            ObjectiveEvents: Array.Empty<Cs2ObjectiveEvent>(),
            BehavioralProfiles: Array.Empty<Cs2BehavioralProfileDemo>(),
            TickRate: TickRate);
}
