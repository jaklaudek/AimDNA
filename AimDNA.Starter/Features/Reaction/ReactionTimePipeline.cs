using System.Text.Json;

namespace AimDNA.Starter;

/// <summary>
/// Milestone #0 vertical slice: integrity → fuse/sync (cal shot + gates) → RT v1 (HasSpotted) → JSON.
/// </summary>
internal sealed class ReactionTimePipeline
{
    private readonly Cs2FusionService _fusionService = new();
    private readonly Cs2GoDemoParserService _goParser = new();

    public async Task<ReactionTimePipelineOutput> RunAsync(
        ReactionTimePipelineRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        PairIntegrityResult? integrity = null;
        if (request.Manifest is not null)
        {
            integrity = PairIntegrityChecker.Check(
                request.Manifest,
                Cs2FusionService.ReadMouseSessionBounds);
            if (!integrity.Passed && request.RequireIntegrityPass)
            {
                throw new InvalidOperationException(
                    "Pair integrity check failed: " + string.Join(" | ", integrity.Errors));
            }
        }

        var parsedDemoJsonPath = request.ParsedDemoJsonPath;
        if (string.IsNullOrWhiteSpace(parsedDemoJsonPath))
        {
            if (string.IsNullOrWhiteSpace(request.DemoPath))
            {
                throw new ArgumentException("Either ParsedDemoJsonPath or DemoPath is required.");
            }

            Directory.CreateDirectory(request.OutputDirectory);
            parsedDemoJsonPath = await _goParser.ParseToJsonAsync(
                request.DemoPath,
                request.OutputDirectory,
                cancellationToken);
        }

        var fused = await _fusionService.FuseAsync(
            parsedDemoJsonPath,
            request.MouseLogPath,
            request.KeyboardLogPath,
            request.LocalPlayerSteamId ?? request.Manifest?.LocalPlayerSteamId,
            cancellationToken);

        // Also persist fused JSON next to RT output for debugging.
        Directory.CreateDirectory(request.OutputDirectory);
        var fusedPath = Path.Combine(
            request.OutputDirectory,
            $"cs2_fused_{Path.GetFileNameWithoutExtension(parsedDemoJsonPath)}_{DateTime.UtcNow:yyyyMMdd_HHmmss}.json");
        await File.WriteAllTextAsync(
            fusedPath,
            JsonSerializer.Serialize(fused, new JsonSerializerOptions { WriteIndented = true }),
            cancellationToken);

        ReactionTimeResult? rtResult = null;
        ReactionTimeResult? rtHasSpottedResult = null;
        ReactionTimeResult? rtV1Result = null;
        FovOnsetComparison? fovComparison = null;
        if (!fused.ExcludedFromRt && fused.SyncPassed)
        {
            var config = request.FeatureConfig ?? FeatureConfig.Default;
            var inputs = MatchInputs.Load(fused, request.Manifest, config.Scope);
            var fov = FovOnsetDetector.Detect(inputs, config.EyeHeight);
            fovComparison = fov.Comparison;
            (rtResult, rtHasSpottedResult, rtV1Result) = ComputeReactionTimes(
                fused,
                parsedDemoJsonPath,
                fov.ForReactionTime(inputs.Sync),
                config.Rt,
                cancellationToken);
        }

        var report = new ReactionTimeMatchReport(
            SchemaVersion: "rt-v3",
            CreatedAtUtc: DateTimeOffset.UtcNow,
            ParsedDemoJsonPath: parsedDemoJsonPath,
            FusedJsonPath: fusedPath,
            MouseLogPath: request.MouseLogPath,
            KeyboardLogPath: request.KeyboardLogPath,
            LocalPlayerSteamId: fused.LocalPlayerSteamId,
            LocalPlayerUserId: fused.LocalPlayerUserId,
            MapName: fused.MapName,
            SyncPassed: fused.SyncPassed,
            ExcludedFromRt: fused.ExcludedFromRt,
            SyncReport: fused.SyncReport,
            Integrity: integrity,
            ReactionTime: rtResult,
            LimitationsNote: rtResult?.LimitationsNote
                             ?? "RT not computed because sync gates failed or match was excluded from RT corpus.",
            ReactionTimeV1: rtV1Result,
            ReactionTimeHasSpottedOnly: rtHasSpottedResult,
            FovOnsets: fovComparison);

        var rtPath = Path.Combine(
            request.OutputDirectory,
            $"cs2_rt_{Path.GetFileNameWithoutExtension(parsedDemoJsonPath)}_{DateTime.UtcNow:yyyyMMdd_HHmmss}.json");
        await File.WriteAllTextAsync(
            rtPath,
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }),
            cancellationToken);

        return new ReactionTimePipelineOutput(rtPath, fusedPath, report);
    }

    /// <summary>RT v2 on FOV onsets (main), RT v2 on HasSpotted onsets, RT v1 per HasSpotted onset — same click set.</summary>
    private static (ReactionTimeResult Fov, ReactionTimeResult HasSpotted, ReactionTimeResult V1) ComputeReactionTimes(
        Cs2FusionResult fused,
        string parsedDemoJsonPath,
        IReadOnlyList<SpottedOnsetTimed> fovOnsets,
        RtConfig rt,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Prefer player-state samples from the parsed demo JSON (includes SpottedEnemySteamIds).
        var parsedJson = File.ReadAllText(parsedDemoJsonPath);
        var parsed = JsonSerializer.Deserialize<Cs2DemoParseResult>(parsedJson)
                     ?? throw new InvalidOperationException("Could not load parsed demo for RT.");

        var localPlayer = new LocalPlayerIdentity(fused.LocalPlayerUserId, fused.LocalPlayerSteamId, fused.LocalPlayerName);
        var samples = (parsed.PlayerStateSamples ?? Array.Empty<Cs2PlayerStateSample>())
            .Where(s => s.Tick.HasValue)
            .Where(s => localPlayer.Matches(s.UserId, s.SteamId))
            .OrderBy(s => s.Tick!.Value)
            .ToList();

        var steamIdByUserId = (parsed.Players ?? Array.Empty<Cs2DemoPlayer>())
            .Where(p => p.UserId.HasValue && p.SteamId is > 0)
            .GroupBy(p => p.UserId!.Value)
            .ToDictionary(g => g.Key, g => g.First().SteamId!.Value);
        var onsets = ReactionTimeCalculator.FindSpottedOnsets(samples, steamIdByUserId: steamIdByUserId);
        var freq = fused.MouseStopwatchFrequency;
        var onsetsTimed = onsets
            .Select(o =>
            {
                double TickToMs(int tick) =>
                    (fused.Qpc0 + (long)Math.Round((tick - fused.Tick0) * fused.QpcPerTick)) * 1000d / freq;
                return new SpottedOnsetTimed(
                    o.Tick,
                    o.EnemySteamId,
                    TickToMs(o.Tick),
                    o.EnemyUserId,
                    o.LastSeenTick is int seen ? TickToMs(seen) : null);
            })
            .ToList();

        var mouse = Cs2FusionService.ReadMouseLog(fused.MouseLogPath);
        var clicksMs = mouse.LeftClickQpcs
            .Select(qpc => qpc * 1000d / freq)
            .ToList();
        var rateLimitedClicksMs = fused.Pairs
            .Where(p => p.MatchStatus == "rate_limited" && p.NearestClickQpc.HasValue)
            .Select(p => p.NearestClickQpc!.Value * 1000d / freq)
            .ToHashSet();

        var clicksWithTick = mouse.LeftClickQpcs
            .Select(qpc => (TimeMs: qpc * 1000d / freq, Tick: fused.Tick0 + (qpc - fused.Qpc0) / fused.QpcPerTick))
            .ToList();
        var sampleTicks = samples.Select(s => s.Tick!.Value).ToList();
        string? ActiveWeaponAt(int tick)
        {
            var idx = sampleTicks.BinarySearch(tick);
            if (idx < 0)
            {
                idx = ~idx - 1;
            }

            return idx >= 0 ? samples[idx].ActiveWeapon : null;
        }

        var excludedClicks = RtClickFilter.Classify(
            clicksWithTick,
            parsed.PlaybackTicks ?? parsed.TickCount,
            ActiveWeaponAt);
        ReactionTimeResult Engagements(IReadOnlyList<SpottedOnsetTimed> onsets) =>
            ReactionTimeCalculator.ComputeEngagements(
                onsets,
                clicksMs,
                rt.AnticipationMs,
                rt.RejectMs,
                rateLimitedClickTimesMs: rateLimitedClicksMs,
                excludedClickReasonsMs: excludedClicks,
                engagementWindowMs: rt.EngagementWindowMs,
                respotMergeMs: rt.RespotMergeMs);

        var v2 = Engagements(onsetsTimed);
        var fov = Engagements(fovOnsets) with { LimitationsNote = FovLimitationsNote };
        var v1 = ReactionTimeCalculator.Compute(
            onsetsTimed,
            clicksMs,
            rt.AnticipationMs,
            rt.RejectMs,
            rateLimitedClickTimesMs: rateLimitedClicksMs,
            excludedClickReasonsMs: excludedClicks);
        return (fov, v2, v1);
    }

    internal const string FovLimitationsNote =
        "RT v2-FOV: onset = HasSpotted ∧ enemy head (origin + eye height) inside the game image of the session's display " +
        "profile; view = demo frames (every 4 ticks) refined with 1 kHz mouse yaw/pitch, sub-tick crossing interpolated. " +
        "While scoped (AWP / SSG 08 / auto-snipers) the weapon's zoom FOV and scoped mouse sensitivity are used " +
        "(ScopedAcceptedCount / MedianAcceptedScopedMs report them separately); no occlusion beyond HasSpotted, enemy render interpolation and " +
        "display latency not corrected. One sample per engagement; ReactionTimeHasSpottedOnly / ReactionTimeV1 kept for comparison.";
}

internal sealed class ReactionTimePipelineRequest
{
    public string? DemoPath { get; init; }
    public string? ParsedDemoJsonPath { get; init; }
    public required string MouseLogPath { get; init; }
    public string? KeyboardLogPath { get; init; }
    public required string OutputDirectory { get; init; }
    public ulong? LocalPlayerSteamId { get; init; }
    public PairManifest? Manifest { get; init; }
    public bool RequireIntegrityPass { get; init; } = true;
    public FeatureConfig? FeatureConfig { get; init; }
}

internal sealed record ReactionTimePipelineOutput(
    string ReactionTimeReportPath,
    string FusedJsonPath,
    ReactionTimeMatchReport Report);

internal sealed record ReactionTimeMatchReport(
    string SchemaVersion,
    DateTimeOffset CreatedAtUtc,
    string ParsedDemoJsonPath,
    string FusedJsonPath,
    string MouseLogPath,
    string? KeyboardLogPath,
    ulong? LocalPlayerSteamId,
    int? LocalPlayerUserId,
    string? MapName,
    bool SyncPassed,
    bool ExcludedFromRt,
    SyncQualityReport? SyncReport,
    PairIntegrityResult? Integrity,
    ReactionTimeResult? ReactionTime,
    string LimitationsNote,
    ReactionTimeResult? ReactionTimeV1 = null,
    ReactionTimeResult? ReactionTimeHasSpottedOnly = null,
    FovOnsetComparison? FovOnsets = null);
