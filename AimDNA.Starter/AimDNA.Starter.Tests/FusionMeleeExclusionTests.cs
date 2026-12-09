using System.Diagnostics;
using System.Text.Json;
using AimDNA.Starter;
using Xunit;

namespace AimDNA.Starter.Tests;

public class FusionMeleeExclusionTests : IDisposable
{
    private const ulong SteamId = 76561198000000001UL;
    private const double TickRate = 64d;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mysz-tests-" + Guid.NewGuid().ToString("N"));

    public FusionMeleeExclusionTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* temp cleanup */ }
    }

    [Fact]
    public async Task Fuse_IgnoresKnifeForCalibrationAndMatching()
    {
        // Knife swing first (click 24 ms off the gun timing relationship) + one auto-swing without a click,
        // then glock taps whose clicks sit exactly on the nominal tick→QPC line (± small jitter).
        var freq = Stopwatch.Frequency;
        var gunTicks = new[] { 300, 360, 430, 520, 600, 700, 820, 950 };
        var jitterMs = new[] { 1.0, -2.0, 0.5, 3.0, -1.5, 2.0, -0.5, 1.0 };
        var fires = new List<Cs2WeaponFireEvent>
        {
            new(100, "me", SteamId, "weapon_knife"),
            new(125, "me", SteamId, "weapon_knife"),
            new(200, "me", SteamId, "weapon_hegrenade")
        };
        fires.AddRange(gunTicks.Select(t => new Cs2WeaponFireEvent(t, "me", SteamId, "weapon_glock")));

        var mousePath = WriteMouseLog(qpcAtTick =>
        {
            var clicks = new List<long> { qpcAtTick(100) + MsToQpc(24, freq) };
            clicks.AddRange(gunTicks.Select((t, i) => qpcAtTick(t) + MsToQpc(jitterMs[i], freq)));
            return clicks;
        });
        var demoPath = WriteParsedDemo(fires);

        var result = await new Cs2FusionService().FuseAsync(demoPath, mousePath, null, SteamId);

        Assert.Equal("weapon_glock", result.CalibrationWeapon);
        Assert.Equal(300, result.CalibrationTick);
        Assert.Equal(3, result.NonGunFireCount);
        Assert.All(
            result.Pairs.Where(p => !WeaponClassifier.IsClickFiredGun(p.Weapon)),
            p => Assert.Equal("excluded_non_gun", p.MatchStatus));
        Assert.Equal(gunTicks.Length, result.MatchedPairCount);
        Assert.Equal(0, result.UnmatchedPairCount);
        Assert.True(result.SyncPassed, result.SyncReport?.FailureReason);
        Assert.True(result.SyncReport!.MedianAbsResidualMs < 3d);
    }

    [Fact]
    public async Task Fuse_ThrowsWhenOnlyMeleeFires()
    {
        var fires = new List<Cs2WeaponFireEvent>
        {
            new(100, "me", SteamId, "weapon_knife"),
            new(140, "me", SteamId, "weapon_knife_t")
        };
        var mousePath = WriteMouseLog(qpcAtTick => new List<long> { qpcAtTick(100), qpcAtTick(140) });
        var demoPath = WriteParsedDemo(fires);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new Cs2FusionService().FuseAsync(demoPath, mousePath, null, SteamId));
        Assert.Contains("broni palnej", ex.Message);
    }

    [Theory]
    [InlineData("weapon_glock", true)]
    [InlineData("weapon_ak47", true)]
    [InlineData("weapon_taser", true)]
    [InlineData("weapon_knife", false)]
    [InlineData("weapon_knife_t", false)]
    [InlineData("weapon_bayonet", false)]
    [InlineData("weapon_hegrenade", false)]
    [InlineData("weapon_flashbang", false)]
    [InlineData("weapon_molotov", false)]
    [InlineData("weapon_c4", false)]
    [InlineData("weapon_unknown", false)]
    [InlineData("weapon_awp", true)]
    [InlineData(null, false)]
    public void Classifier_SeparatesClickFiredGuns(string? weapon, bool expected)
        => Assert.Equal(expected, WeaponClassifier.IsClickFiredGun(weapon));

    private static long MsToQpc(double ms, long freq) => (long)Math.Round(ms * freq / 1000d);

    /// <summary>Writes a real MYSZ v4 log through <see cref="MouseLogWriter"/> (the test thread is the producer).</summary>
    private string WriteMouseLog(Func<Func<int, long>, List<long>> clicksFor)
    {
        var freq = Stopwatch.Frequency;
        var baseQpc = Stopwatch.GetTimestamp() + 10 * freq;
        long QpcAtTick(int tick) => baseQpc + (long)Math.Round(tick * freq / TickRate);

        using var writer = new MouseLogWriter(_dir);
        writer.StartSession("{\"Test\":true}");
        foreach (var qpc in clicksFor(QpcAtTick).OrderBy(q => q))
        {
            writer.TryWrite(new MouseSample { Qpc = qpc, ButtonFlags = RawInputInterop.RI_MOUSE_LEFT_BUTTON_DOWN, BatchSize = 1 });
            writer.TryWrite(new MouseSample { Qpc = qpc + freq / 20, ButtonFlags = RawInputInterop.RI_MOUSE_LEFT_BUTTON_UP, BatchSize = 1 });
        }

        writer.StopSession();
        return Directory.GetFiles(_dir, "mouse_log_*.mll.gz").Single();
    }

    private string WriteParsedDemo(IReadOnlyList<Cs2WeaponFireEvent> fires)
    {
        var parsed = new Cs2DemoParseResult(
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
            Players: Array.Empty<Cs2DemoPlayer>(),
            RoundStartTicks: new[] { 0 },
            WeaponFireEvents: fires,
            PlayerStateSamples: Array.Empty<Cs2PlayerStateSample>(),
            CombatEvents: Array.Empty<Cs2CombatEvent>(),
            LocalPlayerHints: Array.Empty<Cs2LocalPlayerHint>(),
            UtilityEvents: Array.Empty<Cs2UtilityEvent>(),
            ObjectiveEvents: Array.Empty<Cs2ObjectiveEvent>(),
            BehavioralProfiles: Array.Empty<Cs2BehavioralProfileDemo>(),
            TickRate: TickRate);
        var path = Path.Combine(_dir, "cs2_demo_parsed_synthetic.json");
        File.WriteAllText(path, JsonSerializer.Serialize(parsed));
        return path;
    }
}
