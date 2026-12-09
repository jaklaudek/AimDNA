using System.Diagnostics;
using System.Text.Json;
using AimDNA.Starter;
using Xunit;

namespace AimDNA.Starter.Tests;

/// <summary>
/// Drift case from the Inferno 13:5 match (DECISIONS.md): clean click pairs, but the clock runs a few
/// tens of ppm off the nominal tick→QPC slope, which over a full match breaks the 20 ms drift gate.
/// The slope-correction retry in Cs2FusionService.FuseCoreAsync should recover it.
/// </summary>
public class SyncSlopeCorrectionTests : IDisposable
{
    private const ulong LocalSteamId = 76561198000000001UL;
    private const double TickRate = 64d;
    private static readonly long Freq = Stopwatch.Frequency;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mysz-tests-" + Guid.NewGuid().ToString("N"));

    public SyncSlopeCorrectionTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* temp cleanup */ }
    }

    [Fact]
    public async Task Fuse_CorrectsBenignClockPpmDriftInsteadOfExcludingAGoodMatchFromRt()
    {
        // 20 isolated pistol taps spread over a 76,000-tick (~19.8 min) span — long enough that a small,
        // genuine clock-rate mismatch (not a pairing problem) alone pushes the nominal-slope drift gate
        // past its 20 ms/match limit, the same way it did for the real Inferno match.
        var ticks = Enumerable.Range(0, 20).Select(i => 1000 + i * 4000).ToArray();
        const double ppmError = 35d; // benign QPC-vs-server-tick mismatch, well within normal hardware tolerance.
        var nominalTickDurationMs = 1000d / TickRate;
        var trueSlopeMsPerTick = ppmError * 1e-6 * nominalTickDurationMs;

        var fires = ticks
            .Select(t => new Cs2WeaponFireEvent(t, "me", LocalSteamId, "weapon_glock", UserId: 0))
            .ToList();

        var mousePath = WriteMouseLog(qpcAtTick =>
            ticks.Select(t => qpcAtTick(t) + MsToQpc(trueSlopeMsPerTick * (t - ticks[0]))).ToList());
        var demoPath = WriteParsedDemo(fires);

        var result = await new Cs2FusionService().FuseAsync(demoPath, mousePath, null, LocalSteamId);

        Assert.Equal(20, result.MatchedPairCount);
        Assert.NotNull(result.SyncReport);
        Assert.True(result.SyncPassed, result.SyncReport!.FailureReason);
        Assert.False(result.ExcludedFromRt);
        Assert.NotNull(result.SyncReport.SlopeCorrectionAppliedPpm);
        Assert.Equal(ppmError, result.SyncReport.SlopeCorrectionAppliedPpm!.Value, precision: 0);
        Assert.True(result.SyncReport.DriftMsPerMatch < SyncQualityEvaluator.DriftMaxMsPerMatch,
            $"drift={result.SyncReport.DriftMsPerMatch}");

        // Persisted diagnostics reflect the corrected (post-retry) pairs, not the originally-failing ones —
        // this is what lets a future drift investigation skip re-parsing the .dem/mouse log entirely.
        Assert.NotNull(result.SyncReport.MatchedResidualPoints);
        Assert.Equal(20, result.SyncReport.MatchedResidualPoints!.Count);
        Assert.All(result.SyncReport.MatchedResidualPoints, p => Assert.True(Math.Abs(p.ResidualMs) < 5d, $"tick={p.Tick} residual={p.ResidualMs}"));
    }

    [Fact]
    public async Task Fuse_LeavesScatteredBadPairsExcludedFromRt()
    {
        // Same tick layout, but the clicks are scattered rather than lying on one line — a real pairing
        // problem must still fail and stay excluded; the correction must not paper over this.
        var ticks = Enumerable.Range(0, 20).Select(i => 1000 + i * 4000).ToArray();
        var scatterMs = Enumerable.Range(0, 20).Select(i => i % 2 == 0 ? 35.0 : -35.0).ToArray();

        var fires = ticks
            .Select(t => new Cs2WeaponFireEvent(t, "me", LocalSteamId, "weapon_glock", UserId: 0))
            .ToList();

        var mousePath = WriteMouseLog(qpcAtTick =>
            ticks.Select((t, i) => qpcAtTick(t) + MsToQpc(scatterMs[i])).ToList());
        var demoPath = WriteParsedDemo(fires);

        var result = await new Cs2FusionService().FuseAsync(demoPath, mousePath, null, LocalSteamId);

        Assert.False(result.SyncPassed);
        Assert.True(result.ExcludedFromRt);
        Assert.Null(result.SyncReport!.SlopeCorrectionAppliedPpm);

        // Diagnostics are still persisted for a failing/excluded match — that is the whole point: a future
        // "why did this one fail" investigation should not depend on the raw .dem/mouse log still existing.
        Assert.NotNull(result.SyncReport.MatchedResidualPoints);
        Assert.Equal(20, result.SyncReport.MatchedResidualPoints!.Count);
    }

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

    private string WriteParsedDemo(IReadOnlyList<Cs2WeaponFireEvent> fires)
    {
        var path = Path.Combine(_dir, "cs2_demo_parsed_synthetic.json");
        var players = new[] { new Cs2DemoPlayer("me", LocalSteamId, 0, "CounterTerrorist", 1, false) };
        var parsed = new Cs2DemoParseResult(
            DemoPath: "synthetic.dem",
            ParsedAtUtc: DateTimeOffset.UtcNow,
            DemoVersionName: null,
            MapName: "de_test",
            ServerName: null,
            ClientName: null,
            TickCount: 80000,
            PlaybackTicks: 80000,
            PlaybackTimeSeconds: 80000 / TickRate,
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
        File.WriteAllText(path, JsonSerializer.Serialize(parsed));
        return path;
    }
}
