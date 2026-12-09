using System.IO.Compression;
using System.Text.Json;

namespace AimDNA.Starter;

internal sealed class Cs2FusionService
{
    public async Task<(string OutputPath, Cs2FusionResult Result)> FuseToJsonAsync(
        string parsedDemoJsonPath,
        string mouseLogPath,
        string? keyboardLogPath,
        string outputDirectory,
        ulong? localPlayerSteamId = null,
        CancellationToken cancellationToken = default)
    {
        var result = await FuseCoreAsync(
            parsedDemoJsonPath,
            mouseLogPath,
            keyboardLogPath,
            localPlayerSteamId,
            cancellationToken);

        Directory.CreateDirectory(outputDirectory);
        var outputPath = Path.Combine(
            outputDirectory,
            $"cs2_fused_{Path.GetFileNameWithoutExtension(parsedDemoJsonPath)}_{DateTime.UtcNow:yyyyMMdd_HHmmss}.json");
        var json = JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(outputPath, json, cancellationToken);
        return (outputPath, result);
    }

    /// <summary>
    /// Library-friendly fuse that returns the in-memory result (used by RT pipeline / CLI).
    /// </summary>
    public Task<Cs2FusionResult> FuseAsync(
        string parsedDemoJsonPath,
        string mouseLogPath,
        string? keyboardLogPath,
        ulong? localPlayerSteamId = null,
        CancellationToken cancellationToken = default)
        => FuseCoreAsync(
            parsedDemoJsonPath,
            mouseLogPath,
            keyboardLogPath,
            localPlayerSteamId,
            cancellationToken);

    private async Task<Cs2FusionResult> FuseCoreAsync(
        string parsedDemoJsonPath,
        string mouseLogPath,
        string? keyboardLogPath,
        ulong? localPlayerSteamId,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(parsedDemoJsonPath))
        {
            throw new FileNotFoundException("Parsed demo JSON does not exist.", parsedDemoJsonPath);
        }
        if (!File.Exists(mouseLogPath))
        {
            throw new FileNotFoundException("Mouse log does not exist.", mouseLogPath);
        }
        if (!string.IsNullOrWhiteSpace(keyboardLogPath) && !File.Exists(keyboardLogPath))
        {
            throw new FileNotFoundException("Keyboard log does not exist.", keyboardLogPath);
        }

        var parsed = await LoadParsedDemoAsync(parsedDemoJsonPath, cancellationToken);
        var mouse = ReadMouseLog(mouseLogPath);
        var keyboardFrames = string.IsNullOrWhiteSpace(keyboardLogPath)
            ? new List<KeyboardFrame>()
            : ReadKeyboardLog(keyboardLogPath);

        var allRoundStarts = (parsed.RoundStartTicks ?? Array.Empty<int>()).OrderBy(x => x).ToList();
        var demoTickRate = ResolveDemoTickRate(parsed);
        var syncStartTick = ResolveSyncStartTick(parsed.MatchStartTick, allRoundStarts, demoTickRate);
        var demoEndTick = parsed.PlaybackTicks ?? parsed.TickCount;
        var roundStarts = SelectLiveRoundStarts(allRoundStarts, syncStartTick, demoEndTick, demoTickRate).ToList();

        var clickQpcs = mouse.LeftClickQpcs.OrderBy(x => x).ToList();

        var (localPlayer, crossCheck) = ResolveLocalPlayer(
            parsed,
            localPlayerSteamId,
            syncStartTick,
            clickQpcs,
            mouse.StopwatchFrequency,
            demoTickRate,
            mouse.QpcStart);
        var resolvedSteamId = localPlayer.SteamId;
        var autoDetectedSteamId = localPlayerSteamId.HasValue ? null : localPlayer.SteamId;

        var allWeaponFires = (parsed.WeaponFireEvents ?? Array.Empty<Cs2WeaponFireEvent>())
            .Where(e => e.Tick.HasValue)
            .Where(e => localPlayer.Matches(e.UserId, e.SteamId))
            .OrderBy(e => e.Tick!.Value)
            .ToList();

        var weaponFires = allWeaponFires
            .Where(e => e.Tick!.Value >= syncStartTick)
            .ToList();

        if (weaponFires.Count == 0 && allWeaponFires.Count > 0)
        {
            weaponFires = allWeaponFires;
        }

        if (weaponFires.Count == 0 || clickQpcs.Count == 0)
        {
            if (!localPlayer.IsUnresolved && allWeaponFires.Count == 0)
            {
                throw new InvalidOperationException(
                    $"Brak WeaponFireEvents dla gracza {localPlayer.Describe()} w wybranym parser JSON. " +
                    "Sprawdź ustawione SteamID albo wybierz demo, w którym ten gracz oddawał strzały.");
            }

            throw new InvalidOperationException(
                "Brak danych kotwiczących: potrzebne są WeaponFireEvents (Tick) z parsera oraz kliknięcia LPM w logu myszy. " +
                "Upewnij się, że używasz nowo wygenerowanego pliku cs2_demo_parsed_*.json.");
        }

        var combatEvents = (parsed.CombatEvents ?? Array.Empty<Cs2CombatEvent>()).ToList();
        var utilityEvents = (parsed.UtilityEvents ?? Array.Empty<Cs2UtilityEvent>()).ToList();
        var playerStates = (parsed.PlayerStateSamples ?? Array.Empty<Cs2PlayerStateSample>())
            .Where(s => localPlayer.Matches(s.UserId, s.SteamId))
            .Where(s => s.Tick.HasValue)
            .OrderBy(s => s.Tick!.Value)
            .ToList();

        // Only click-fired guns are 1:1 with Mouse1_Down; melee/utility fires stay in the output but never sync.
        var syncFires = weaponFires.Where(f => WeaponClassifier.IsClickFiredGun(f.Weapon)).ToList();
        if (syncFires.Count == 0)
        {
            throw new InvalidOperationException(
                $"Brak strzałów z broni palnej (po wykluczeniu noża/granatów: {weaponFires.Count} weapon_fire) — " +
                "nie da się skalibrować synchronizacji. Oddaj celowy strzał z pistoletu na początku sesji.");
        }

        // One trigger pull produces one Mouse1_Down but N weapon_fire events on automatic weapons,
        // so only the first shot of each burst may consume a click.
        var triggerPullStarts = MarkTriggerPullStarts(syncFires, demoTickRate);
        var calibrationFires = syncFires
            .Where((_, i) => triggerPullStarts[i])
            .ToList();
        var triggerPullTicks = calibrationFires.Select(f => f.Tick!.Value).ToList();
        var triggerPullWeapons = calibrationFires.Select(f => f.Weapon).ToList();
        var previousSameWeaponTicks = new List<int?>(calibrationFires.Count);
        for (var i = 0; i < syncFires.Count; i++)
        {
            if (!triggerPullStarts[i])
            {
                continue;
            }

            var sameWeaponPrevious = i > 0 &&
                string.Equals(syncFires[i - 1].Weapon, syncFires[i].Weapon, StringComparison.OrdinalIgnoreCase);
            previousSameWeaponTicks.Add(sameWeaponPrevious ? syncFires[i - 1].Tick!.Value : null);
        }

        // Explicit calibration-shot anchor: first post-warmup gun trigger-pull fire ↔ Mouse1_Down.
        var model = BuildCalibrationAnchoredModel(
            calibrationFires,
            clickQpcs,
            mouse.StopwatchFrequency,
            demoTickRate,
            mouse.QpcStart);
        var nominalQpcPerTick = model.QpcPerTick;
        var tick0 = model.Tick0;
        var calibrationTick = model.CalibrationTick;
        var calibrationClickQpc = model.CalibrationClickQpc;

        const double robustMatchWindowMs = 250d;
        var robustMatchWindowQpc = (long)Math.Round(mouse.StopwatchFrequency * (robustMatchWindowMs / 1000d));

        // A single anchor click carries its own sub-tick phase (up to ±1 tick) into every prediction;
        // this is reported once, against the nominal slope, as a diagnostic (not re-done per retry below).
        var anchorMatches = MatchTriggerPulls(triggerPullTicks, clickQpcs, tick0, model.Qpc0, nominalQpcPerTick, robustMatchWindowQpc);
        var anchorResidualsQpc = MatchedResidualsQpc(triggerPullTicks, anchorMatches, tick0, model.Qpc0, nominalQpcPerTick);
        double? anchorOnlyMedianAbsMs = anchorResidualsQpc.Count == 0
            ? null
            : Median(anchorResidualsQpc.Select(x => Math.Abs(x) * 1000d / mouse.StopwatchFrequency).ToList());

        // The constant offset b is re-estimated as the median residual over all matched pulls for whichever
        // slope is in use (nominal first; a corrected slope below re-runs this same refinement against it).
        // Clicks issued before the weapon could cycle fire late by design, so they would bias the offset;
        // they are dropped from the median and re-marked against the refined offset.
        (long Qpc0, long OffsetRefinementQpc, long?[] PullMatches, bool[] RateLimited) RefineOffset(double qpcPerTickForPass)
        {
            var matches = MatchTriggerPulls(triggerPullTicks, clickQpcs, tick0, model.Qpc0, qpcPerTickForPass, robustMatchWindowQpc);
            long offsetQpc = 0;
            var qpc0ForPass = model.Qpc0;
            var rateLimitedForPass = new bool[triggerPullTicks.Count];
            for (var pass = 0; pass < 2; pass++)
            {
                var residualsForOffset = MatchedResidualsQpc(
                    triggerPullTicks, matches, tick0, model.Qpc0, qpcPerTickForPass, exclude: rateLimitedForPass);
                offsetQpc = residualsForOffset.Count >= SyncQualityEvaluator.MinMatchedPairs
                    ? (long)Math.Round(Median(residualsForOffset.Select(x => (double)x).ToList()))
                    : 0L;
                qpc0ForPass = model.Qpc0 + offsetQpc;
                matches = offsetQpc == 0
                    ? matches
                    : MatchTriggerPulls(triggerPullTicks, clickQpcs, tick0, qpc0ForPass, qpcPerTickForPass, robustMatchWindowQpc);

                var anyRateLimited = false;
                for (var i = 0; i < triggerPullTicks.Count; i++)
                {
                    double? residualMs = matches[i] is long click
                        ? (click - (qpc0ForPass + (long)Math.Round((triggerPullTicks[i] - tick0) * qpcPerTickForPass))) * 1000d / mouse.StopwatchFrequency
                        : null;
                    rateLimitedForPass[i] = IsRateLimitedPull(
                        triggerPullTicks[i], previousSameWeaponTicks[i], triggerPullWeapons[i], residualMs, demoTickRate);
                    anyRateLimited |= rateLimitedForPass[i];
                }

                if (!anyRateLimited)
                {
                    break;
                }
            }

            return (qpc0ForPass, offsetQpc, matches, rateLimitedForPass);
        }

        (List<FusedShotPair> Pairs, int MatchedCount, int UnmatchedCount, int RateLimitedCount, int NonGunFireCount) BuildPairs(
            double qpcPerTickForPass, long qpc0ForPass, long?[] pullMatchesForPass, bool[] rateLimitedForPass)
        {
            var pairsForPass = new List<FusedShotPair>(capacity: weaponFires.Count);
            var matchedCountForPass = 0;
            var unmatchedCountForPass = 0;
            var rateLimitedCountForPass = 0;
            var nonGunFireCountForPass = 0;
            var syncIndex = 0;
            var pullIndex = 0;
            var burstIndex = -1;
            var shotIndexInBurst = 0;
            long? currentBurstClickQpc = null;
            for (var i = 0; i < weaponFires.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fire = weaponFires[i];
                var tick = fire.Tick!.Value;
                var predictedQpc = qpc0ForPass + (long)Math.Round((tick - tick0) * qpcPerTickForPass);
                var isGun = WeaponClassifier.IsClickFiredGun(fire.Weapon);
                var isTriggerPullStart = isGun && triggerPullStarts[syncIndex];
                if (isGun)
                {
                    syncIndex++;
                }

                long? nearestClick;
                double? clickDeltaMs = null;
                string matchStatus;

                if (!isGun)
                {
                    nearestClick = null;
                    matchStatus = "excluded_non_gun";
                    nonGunFireCountForPass++;
                }
                else if (isTriggerPullStart)
                {
                    burstIndex++;
                    shotIndexInBurst = 0;

                    var isRateLimited = rateLimitedForPass[pullIndex];
                    nearestClick = pullMatchesForPass[pullIndex++];
                    if (nearestClick.HasValue && isRateLimited)
                    {
                        clickDeltaMs = (nearestClick.Value - predictedQpc) * 1000d / mouse.StopwatchFrequency;
                        matchStatus = "rate_limited";
                        rateLimitedCountForPass++;
                    }
                    else if (nearestClick.HasValue)
                    {
                        clickDeltaMs = (nearestClick.Value - predictedQpc) * 1000d / mouse.StopwatchFrequency;
                        matchStatus = "matched";
                        matchedCountForPass++;
                    }
                    else
                    {
                        matchStatus = "unmatched";
                        unmatchedCountForPass++;
                    }

                    currentBurstClickQpc = nearestClick;
                }
                else
                {
                    shotIndexInBurst++;
                    nearestClick = currentBurstClickQpc;
                    matchStatus = "in_burst";
                }

                var keyboardCenterQpc = nearestClick ?? predictedQpc;
                var keyStats = BuildKeyboardWindowStats(keyboardFrames, keyboardCenterQpc, mouse.StopwatchFrequency);

                var roundIndex = ResolveRoundIndex(tick, roundStarts);
                var ticksSinceRoundStart = ResolveTicksSinceRoundStart(tick, roundStarts);
                var state = InterpolatePlayerState(playerStates, tick);
                var hitResult = ResolveHitResult(combatEvents, tick, localPlayer);
                var isFlashed = IsPlayerFlashedAtTick(utilityEvents, tick, localPlayer, demoTickRate);

                pairsForPass.Add(new FusedShotPair(
                    Tick: tick,
                    PlayerName: fire.PlayerName,
                    SteamId: fire.SteamId,
                    Weapon: fire.Weapon,
                    PredictedClickQpc: predictedQpc,
                    NearestClickQpc: nearestClick,
                    ClickDeltaMs: clickDeltaMs,
                    KeyboardWindow: keyStats,
                    MatchStatus: matchStatus,
                    IsTriggerPullStart: isTriggerPullStart,
                    BurstIndex: burstIndex,
                    ShotIndexInBurst: shotIndexInBurst,
                    RoundIndex: roundIndex,
                    TicksSinceRoundStart: ticksSinceRoundStart,
                    PlayerX: state?.X,
                    PlayerY: state?.Y,
                    PlayerZ: state?.Z,
                    Pitch: state?.Pitch,
                    Yaw: state?.Yaw,
                    VelocityX: state?.VelocityX,
                    VelocityY: state?.VelocityY,
                    IsDucking: state?.IsDucking,
                    IsWalking: state?.IsWalking,
                    HitResult: hitResult,
                    IsFlashed: isFlashed,
                    UserId: fire.UserId));
            }

            return (pairsForPass, matchedCountForPass, unmatchedCountForPass, rateLimitedCountForPass, nonGunFireCountForPass);
        }

        static List<(int Tick, double ResidualMs)> ExtractMatchedResidualPoints(List<FusedShotPair> pairsForPass) =>
            pairsForPass
                .Where(p => p.IsTriggerPullStart && p.MatchStatus == "matched" && p.ClickDeltaMs.HasValue)
                .Select(p => (p.Tick, ResidualMs: p.ClickDeltaMs!.Value))
                .ToList();

        var qpcPerTick = nominalQpcPerTick;
        var (qpc0, offsetRefinementQpc, pullMatches, rateLimited) = RefineOffset(qpcPerTick);
        var (pairs, matchedCount, unmatchedCount, rateLimitedCount, nonGunFireCount) = BuildPairs(qpcPerTick, qpc0, pullMatches, rateLimited);
        var matchedResidualPoints = ExtractMatchedResidualPoints(pairs);
        var syncReport = SyncQualityEvaluator.Evaluate(
            matchedResidualPoints,
            calibrationTick,
            calibrationClickQpc,
            tick0,
            qpc0,
            qpcPerTick,
            calibrationWeapon: calibrationFires[0].Weapon,
            offsetRefinementMs: offsetRefinementQpc * 1000d / mouse.StopwatchFrequency,
            anchorOnlyMedianAbsResidualMs: anchorOnlyMedianAbsMs,
            tickRateHz: demoTickRate);

        // Nominal slope assumes QPC and the server tick clock run at the same rate; in practice they differ
        // by tens of ppm, which over a long match can fail the drift gate even with clean pairs.
        // If only drift/median fails and residuals lie on one line (high inlier share), refit the slope once
        // and redo the offset refinement. Logged as SlopeCorrectionAppliedPpm. Scattered pairs stay excluded.
        if (SyncQualityEvaluator.ShouldAttemptSlopeCorrection(syncReport))
        {
            var fit = SyncQualityEvaluator.FitDriftLine(matchedResidualPoints, demoTickRate);
            if (fit is { } f && f.InlierShare >= SyncQualityEvaluator.SlopeCorrectionMinInlierShare)
            {
                var correctedQpcPerTick = nominalQpcPerTick + f.SlopeMsPerTick * mouse.StopwatchFrequency / 1000d;
                var (qpc0B, offsetRefinementQpcB, pullMatchesB, rateLimitedB) = RefineOffset(correctedQpcPerTick);
                var (pairsB, matchedCountB, unmatchedCountB, rateLimitedCountB, nonGunFireCountB) = BuildPairs(
                    correctedQpcPerTick, qpc0B, pullMatchesB, rateLimitedB);
                var matchedResidualPointsB = ExtractMatchedResidualPoints(pairsB);
                var syncReportB = SyncQualityEvaluator.Evaluate(
                    matchedResidualPointsB,
                    calibrationTick,
                    calibrationClickQpc,
                    tick0,
                    qpc0B,
                    correctedQpcPerTick,
                    calibrationWeapon: calibrationFires[0].Weapon,
                    offsetRefinementMs: offsetRefinementQpcB * 1000d / mouse.StopwatchFrequency,
                    anchorOnlyMedianAbsResidualMs: anchorOnlyMedianAbsMs,
                    tickRateHz: demoTickRate,
                    slopeCorrectionAppliedPpm: f.DriftPpm);

                // Use the corrected slope only if it turns fail into pass.
                if (syncReportB.SyncPassed)
                {
                    qpcPerTick = correctedQpcPerTick;
                    qpc0 = qpc0B;
                    offsetRefinementQpc = offsetRefinementQpcB;
                    pairs = pairsB;
                    matchedCount = matchedCountB;
                    unmatchedCount = unmatchedCountB;
                    rateLimitedCount = rateLimitedCountB;
                    nonGunFireCount = nonGunFireCountB;
                    matchedResidualPoints = matchedResidualPointsB;
                    syncReport = syncReportB;
                }
            }
        }

        // Keep the pairs that fed the gates (a few KB) for later drift debugging.
        syncReport = syncReport with
        {
            MatchedResidualPoints = matchedResidualPoints
                .Select(p => new SyncResidualPoint(p.Tick, p.ResidualMs))
                .ToList(),
        };

        // Rate-limited pulls did consume a click, so they count toward coverage but not toward the gates.
        var triggerPullCount = matchedCount + rateLimitedCount + unmatchedCount;
        var matchCoverage = triggerPullCount == 0 ? 0d : (matchedCount + rateLimitedCount) * 100d / triggerPullCount;

        string? syncQualityWarning = syncReport.SyncPassed
            ? (matchCoverage < 70d
                ? $"Umiarkowane pokrycie dopasowań: {matchedCount + rateLimitedCount}/{triggerPullCount} ({matchCoverage:F1}%)."
                : null)
            : syncReport.FailureReason ??
              "Sync gates failed — match flagged and excluded from RT corpus.";
        if (crossCheck.Warning is not null)
        {
            syncQualityWarning = syncQualityWarning is null
                ? crossCheck.Warning
                : syncQualityWarning + " " + crossCheck.Warning;
        }

        return new Cs2FusionResult(
            ParsedDemoJsonPath: parsedDemoJsonPath,
            MouseLogPath: mouseLogPath,
            KeyboardLogPath: keyboardLogPath,
            CreatedAtUtc: DateTimeOffset.UtcNow,
            MouseStopwatchFrequency: mouse.StopwatchFrequency,
            MouseSessionGuid: mouse.SessionGuid,
            LocalPlayerSteamId: resolvedSteamId,
            AutoDetectedSteamId: autoDetectedSteamId,
            MapName: parsed.MapName,
            RoundsDetected: roundStarts.Count,
            MatchStartTick: parsed.MatchStartTick,
            MatchStartTickRaw: parsed.MatchStartTickRaw,
            MatchStartSource: parsed.MatchStartSource,
            SyncStartTick: syncStartTick,
            DemoTickRate: demoTickRate,
            Tick0: tick0,
            Qpc0: qpc0,
            QpcPerTick: qpcPerTick,
            MatchingMode: "gun_calibration_shot_plus_multishot_median_offset",
            MatchWindowMs: robustMatchWindowMs,
            PairCount: pairs.Count,
            TriggerPullCount: triggerPullCount,
            MatchedPairCount: matchedCount,
            UnmatchedPairCount: unmatchedCount,
            MatchCoveragePercent: matchCoverage,
            SyncQualityWarning: syncQualityWarning,
            Pairs: pairs,
            SyncReport: syncReport,
            SyncPassed: syncReport.SyncPassed,
            ExcludedFromRt: !syncReport.SyncPassed,
            CalibrationTick: calibrationTick,
            CalibrationClickQpc: calibrationClickQpc,
            CalibrationWeapon: calibrationFires[0].Weapon,
            NonGunFireCount: nonGunFireCount,
            RateLimitedPullCount: rateLimitedCount,
            LocalPlayerUserId: localPlayer.UserId,
            LocalPlayerName: localPlayer.Name,
            LocalPlayerCrossCheck: crossCheck);
    }

    /// <summary>
    /// A follow-up pull fired at the weapon's cycle limit whose click came earlier than one half
    /// tick before the predicted time: the click was registered, the gun fired once it could cycle.
    /// Its weapon_fire tick no longer reflects click time, so it must not feed sync gates or RT.
    /// </summary>
    internal static bool IsRateLimitedPull(
        int tick,
        int? previousSameWeaponTick,
        string? weapon,
        double? clickResidualMs,
        double tickRate)
    {
        if (!previousSameWeaponTick.HasValue || !clickResidualMs.HasValue)
        {
            return false;
        }

        if (WeaponClassifier.GetCycleTimeSeconds(weapon) is not double cycleSeconds)
        {
            return false;
        }

        var cycleLimitTicks = (int)Math.Ceiling(cycleSeconds * tickRate) + 1;
        var halfTickMs = 500d / tickRate;
        return tick - previousSameWeaponTick.Value <= cycleLimitTicks && clickResidualMs.Value < -halfTickMs;
    }

    private static long?[] MatchTriggerPulls(
        IReadOnlyList<int> ticks,
        IReadOnlyList<long> clickQpcs,
        int tick0,
        long qpc0,
        double qpcPerTick,
        long windowQpc)
    {
        var result = new long?[ticks.Count];
        var lastMatchedClickIndex = -1;
        for (var i = 0; i < ticks.Count; i++)
        {
            var predicted = qpc0 + (long)Math.Round((ticks[i] - tick0) * qpcPerTick);
            var idx = FindNearestForwardIndexWithinWindow(clickQpcs, predicted, lastMatchedClickIndex + 1, windowQpc);
            if (idx.HasValue)
            {
                result[i] = clickQpcs[idx.Value];
                lastMatchedClickIndex = idx.Value;
            }
        }

        return result;
    }

    private static List<long> MatchedResidualsQpc(
        IReadOnlyList<int> ticks,
        IReadOnlyList<long?> matches,
        int tick0,
        long qpc0,
        double qpcPerTick,
        IReadOnlyList<bool>? exclude = null)
    {
        var residuals = new List<long>(ticks.Count);
        for (var i = 0; i < ticks.Count; i++)
        {
            if (exclude is not null && exclude[i])
            {
                continue;
            }

            if (matches[i] is long click)
            {
                residuals.Add(click - (qpc0 + (long)Math.Round((ticks[i] - tick0) * qpcPerTick)));
            }
        }

        return residuals;
    }

    private static double Median(List<double> values)
    {
        values.Sort();
        var mid = values.Count / 2;
        return values.Count % 2 == 1 ? values[mid] : (values[mid - 1] + values[mid]) / 2d;
    }

    internal static (Guid SessionGuid, long? EpochStartMs, long? EpochEndMs) ReadMouseSessionBounds(string path)
    {
        var mouse = ReadMouseLog(path);
        return (mouse.SessionGuid, mouse.EpochStartMs, mouse.EpochEndMs);
    }

    /// <summary>Residual tolerance for counting a candidate's trigger pull as explained by a click.</summary>
    private const double CandidateMatchToleranceMs = 16d;

    /// <summary>
    /// The configured SteamID identifies the local player when it maps to exactly one shooter.
    /// Otherwise (unset, absent, or shared by several UserIds) the shooter whose gun trigger pulls
    /// best line up with Mouse1_Down — same calibration + median-offset scoring as the sync — wins.
    /// Every candidate is scored so the fused JSON can report whether both methods agree.
    /// </summary>
    internal static (LocalPlayerIdentity Player, LocalPlayerCrossCheck CrossCheck) ResolveLocalPlayer(
        Cs2DemoParseResult parsed,
        ulong? configuredSteamId,
        int syncStartTick,
        IReadOnlyList<long> clickQpcs,
        long stopwatchFrequency,
        double tickRate,
        long qpcStart)
    {
        var allFires = (parsed.WeaponFireEvents ?? Array.Empty<Cs2WeaponFireEvent>())
            .Where(e => e.Tick.HasValue && (e.UserId.HasValue || e.SteamId is > 0))
            .OrderBy(e => e.Tick!.Value)
            .ToList();
        var liveFires = allFires.Where(e => e.Tick!.Value >= syncStartTick).ToList();
        if (liveFires.Count == 0)
        {
            liveFires = allFires;
        }

        var candidates = liveFires
            .GroupBy(e => e.UserId.HasValue ? (long)e.UserId.Value : -(long)(e.SteamId!.Value % long.MaxValue) - 1)
            .Select(g =>
            {
                var fires = g.ToList();
                var identity = new LocalPlayerIdentity(
                    fires[0].UserId,
                    fires.Select(f => f.SteamId).FirstOrDefault(s => s is > 0)
                        ?? parsed.Players?.FirstOrDefault(p => p.UserId.HasValue && p.UserId == fires[0].UserId)?.SteamId,
                    fires.Select(f => f.PlayerName).LastOrDefault(n => !string.IsNullOrEmpty(n)));
                return ScoreCandidate(identity, fires, clickQpcs, stopwatchFrequency, tickRate, qpcStart);
            })
            .OrderByDescending(c => c.MatchedPullsWithinTolerance)
            .ThenBy(c => c.MedianAbsResidualMs ?? double.MaxValue)
            .ThenByDescending(c => c.GunFireCount)
            .ToList();

        var best = candidates.FirstOrDefault(c => c.MatchedPullsWithinTolerance > 0) ?? candidates.FirstOrDefault();

        LocalPlayerCandidateScore? configured = null;
        LocalPlayerIdentity selected;
        string source;
        string? warning = null;
        if (configuredSteamId.HasValue)
        {
            var withSteamId = candidates.Where(c => c.Player.SteamId == configuredSteamId.Value).ToList();
            if (withSteamId.Count == 1)
            {
                configured = withSteamId[0];
                selected = configured.Player;
                source = "configured_steam_id";
            }
            else if (withSteamId.Count > 1)
            {
                configured = withSteamId[0];
                selected = configured.Player;
                source = "click_match_fallback_ambiguous_steam_id";
                warning = $"SteamID {configuredSteamId.Value} należy do {withSteamId.Count} graczy w demo — wybrano najlepiej dopasowanego do kliknięć ({selected.Describe()}).";
            }
            else if (best is not null)
            {
                selected = best.Player;
                source = "click_match_fallback_steam_id_not_found";
                warning = $"Skonfigurowane SteamID {configuredSteamId.Value} nie strzela w tym demo — użyto gracza najlepiej dopasowanego do kliknięć: {selected.Describe()}.";
            }
            else
            {
                selected = new LocalPlayerIdentity(null, configuredSteamId, null);
                source = "configured_steam_id_no_fires";
            }

            if (configured is not null && best is not null && !best.Player.SameAs(configured.Player))
            {
                warning ??= $"Niezgodność gracza lokalnego: SteamID {configuredSteamId.Value} ({configured.Player.Describe()}) " +
                            $"wyjaśnia {configured.MatchedPullsWithinTolerance}/{configured.PullCount} pociągnięć spustu, " +
                            $"a najlepiej pasuje {best.Player.Describe()} z {best.MatchedPullsWithinTolerance}/{best.PullCount}. Sprawdź SteamID.";
            }
        }
        else if (best is not null)
        {
            selected = best.Player;
            source = "click_match_auto";
        }
        else
        {
            selected = new LocalPlayerIdentity(null, null, null);
            source = "unresolved";
        }

        var crossCheck = new LocalPlayerCrossCheck(
            ConfiguredSteamId: configuredSteamId,
            ConfiguredUserId: configured?.Player.UserId,
            SelectedUserId: selected.UserId,
            SelectedSteamId: selected.SteamId,
            SelectedName: selected.Name,
            SelectionSource: source,
            BestMatchUserId: best?.Player.UserId,
            BestMatchSteamId: best?.Player.SteamId,
            BestMatchName: best?.Player.Name,
            Agrees: best is null || best.Player.SameAs(selected),
            Warning: warning,
            Candidates: candidates);
        return (selected, crossCheck);
    }

    private static LocalPlayerCandidateScore ScoreCandidate(
        LocalPlayerIdentity player,
        IReadOnlyList<Cs2WeaponFireEvent> fires,
        IReadOnlyList<long> clickQpcs,
        long stopwatchFrequency,
        double tickRate,
        long qpcStart)
    {
        var gunFires = fires.Where(f => WeaponClassifier.IsClickFiredGun(f.Weapon)).ToList();
        var starts = MarkTriggerPullStarts(gunFires, tickRate);
        var pulls = gunFires.Where((_, i) => starts[i]).ToList();
        if (pulls.Count == 0 || clickQpcs.Count == 0)
        {
            return new LocalPlayerCandidateScore(player, gunFires.Count, pulls.Count, 0, null);
        }

        FusionModel model;
        try
        {
            model = BuildCalibrationAnchoredModel(pulls, clickQpcs, stopwatchFrequency, tickRate, qpcStart);
        }
        catch (InvalidOperationException)
        {
            return new LocalPlayerCandidateScore(player, gunFires.Count, pulls.Count, 0, null);
        }

        var ticks = pulls.Select(f => f.Tick!.Value).ToList();
        var windowQpc = (long)Math.Round(stopwatchFrequency * 0.25d);
        var anchorMatches = MatchTriggerPulls(ticks, clickQpcs, model.Tick0, model.Qpc0, model.QpcPerTick, windowQpc);
        var anchorResiduals = MatchedResidualsQpc(ticks, anchorMatches, model.Tick0, model.Qpc0, model.QpcPerTick);
        var qpc0 = model.Qpc0 + (anchorResiduals.Count == 0
            ? 0L
            : (long)Math.Round(Median(anchorResiduals.Select(x => (double)x).ToList())));
        var matches = MatchTriggerPulls(ticks, clickQpcs, model.Tick0, qpc0, model.QpcPerTick, windowQpc);
        var absResidualsMs = MatchedResidualsQpc(ticks, matches, model.Tick0, qpc0, model.QpcPerTick)
            .Select(r => Math.Abs(r) * 1000d / stopwatchFrequency)
            .ToList();
        var withinTolerance = absResidualsMs.Count(r => r <= CandidateMatchToleranceMs);
        return new LocalPlayerCandidateScore(
            player,
            gunFires.Count,
            pulls.Count,
            withinTolerance,
            absResidualsMs.Count == 0 ? null : Median(absResidualsMs));
    }

    private static Cs2PlayerStateSample? InterpolatePlayerState(
        IReadOnlyList<Cs2PlayerStateSample> sortedSamples,
        int tick)
    {
        if (sortedSamples.Count == 0)
        {
            return null;
        }

        var lo = 0;
        var hi = sortedSamples.Count - 1;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) / 2);
            if (sortedSamples[mid].Tick!.Value < tick)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        if (sortedSamples[lo].Tick!.Value == tick)
        {
            return sortedSamples[lo];
        }

        if (lo > 0)
        {
            var before = sortedSamples[lo - 1];
            var after = sortedSamples[lo];
            var deltaBefore = tick - before.Tick!.Value;
            var deltaAfter = after.Tick!.Value - tick;
            return deltaBefore <= deltaAfter ? before : after;
        }

        return sortedSamples[lo];
    }

    private static FusedHitResult? ResolveHitResult(
        IReadOnlyList<Cs2CombatEvent> combatEvents,
        int fireTick,
        LocalPlayerIdentity attacker)
    {
        if (combatEvents.Count == 0 || attacker.IsUnresolved)
        {
            return null;
        }

        const int tickWindow = 16;

        Cs2CombatEvent? bestHurt = null;
        Cs2CombatEvent? bestKill = null;
        var bestDelta = int.MaxValue;

        foreach (var evt in combatEvents)
        {
            if (!evt.Tick.HasValue || !attacker.Matches(evt.AttackerUserId, evt.AttackerSteamId))
            {
                continue;
            }

            var delta = evt.Tick.Value - fireTick;
            if (delta < 0 || delta > tickWindow)
            {
                continue;
            }

            if (evt.EventType == "player_hurt" && delta < bestDelta)
            {
                bestHurt = evt;
                bestDelta = delta;
            }
            else if (evt.EventType == "player_death")
            {
                bestKill = evt;
            }
        }

        if (bestHurt is null && bestKill is null)
        {
            return null;
        }

        var primary = bestHurt ?? bestKill!;
        return new FusedHitResult(
            VictimName: primary.VictimName,
            VictimSteamId: primary.VictimSteamId,
            HitGroup: primary.HitGroup,
            Damage: bestHurt?.Damage,
            IsKill: bestKill is not null,
            IsHeadshot: (bestKill?.HitGroup ?? bestHurt?.HitGroup ?? 0) == 1,
            VictimUserId: primary.VictimUserId);
    }

    private static bool IsPlayerFlashedAtTick(
        IReadOnlyList<Cs2UtilityEvent> utilityEvents,
        int tick,
        LocalPlayerIdentity player,
        double tickRate)
    {
        if (utilityEvents.Count == 0 || player.IsUnresolved)
        {
            return false;
        }

        foreach (var evt in utilityEvents)
        {
            if (evt.EventType != "flash_effect" || !player.Matches(evt.VictimUserId, evt.VictimSteamId))
            {
                continue;
            }

            if (!evt.Tick.HasValue || !evt.EffectDurationSeconds.HasValue)
            {
                continue;
            }

            var flashStartTick = evt.Tick.Value;
            var flashEndTick = flashStartTick + (int)(evt.EffectDurationSeconds.Value * tickRate);
            if (tick >= flashStartTick && tick <= flashEndTick)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Round starts of the live match. The sync start (match_started announce) lands at the end of
    /// round 1 freeze time, so the round_start just before it still belongs to the match; a warmup
    /// round_start minutes earlier does not. A round_start in the last seconds of the demo has no
    /// playable time and is dropped.
    /// </summary>
    internal static IReadOnlyList<int> SelectLiveRoundStarts(
        IReadOnlyList<int> sortedRoundStarts,
        int syncStartTick,
        int? demoEndTick,
        double tickRate)
    {
        if (sortedRoundStarts.Count == 0)
        {
            return sortedRoundStarts;
        }

        var maxFreezeLeadTicks = (int)Math.Round(tickRate * MaxRoundStartLeadBeforeSyncSeconds);
        var live = sortedRoundStarts.Where(t => t >= syncStartTick).ToList();
        var precedingStarts = sortedRoundStarts.Where(t => t < syncStartTick).ToList();
        if (precedingStarts.Count > 0 && syncStartTick - precedingStarts[^1] <= maxFreezeLeadTicks)
        {
            live.Insert(0, precedingStarts[^1]);
        }

        if (demoEndTick is int end && live.Count > 1)
        {
            var minPlayableTicks = (int)Math.Round(tickRate * MinTrailingRoundPlayableSeconds);
            if (end - live[^1] < minPlayableTicks)
            {
                live.RemoveAt(live.Count - 1);
            }
        }

        return live.Count > 0 ? live : sortedRoundStarts;
    }

    private const double MaxRoundStartLeadBeforeSyncSeconds = 30d;
    private const double MinTrailingRoundPlayableSeconds = 5d;

    private static int ResolveRoundIndex(int tick, IReadOnlyList<int> roundStarts)
    {
        if (roundStarts.Count == 0)
        {
            return 1;
        }

        var index = 0;
        for (var i = 0; i < roundStarts.Count; i++)
        {
            if (roundStarts[i] <= tick)
            {
                index = i + 1;
            }
            else
            {
                break;
            }
        }

        return Math.Max(1, index);
    }

    private static int? ResolveTicksSinceRoundStart(int tick, IReadOnlyList<int> roundStarts)
    {
        if (roundStarts.Count == 0)
        {
            return null;
        }

        int? roundStartTick = null;
        for (var i = roundStarts.Count - 1; i >= 0; i--)
        {
            if (roundStarts[i] <= tick)
            {
                roundStartTick = roundStarts[i];
                break;
            }
        }

        return roundStartTick.HasValue ? tick - roundStartTick.Value : null;
    }

    private static async Task<Cs2DemoParseResult> LoadParsedDemoAsync(string path, CancellationToken ct)
    {
        var json = await File.ReadAllTextAsync(path, ct);
        var parsed = JsonSerializer.Deserialize<Cs2DemoParseResult>(json);
        if (parsed is null)
        {
            throw new InvalidOperationException("Nie udało się odczytać JSON parsera demo.");
        }

        if (parsed.WeaponFireEvents is null)
        {
            throw new InvalidOperationException(
                "Wybrany JSON nie zawiera sekcji WeaponFireEvents. " +
                "Najpierw ponownie uruchom parser demo na aktualnej wersji aplikacji.");
        }

        return parsed;
    }

    /// <summary>
    /// First demo tick used for sync. Prefer parser MatchStartTick (end of warmup).
    /// For older JSON without that field, detect the warmup→live gap between round_starts.
    /// </summary>
    private static int ResolveSyncStartTick(
        int? matchStartTick,
        IReadOnlyList<int> roundStarts,
        double tickRate)
    {
        if (matchStartTick is int explicitStart && explicitStart > 0)
        {
            return explicitStart;
        }

        if (roundStarts.Count == 0)
        {
            return 0;
        }

        if (roundStarts.Count >= 2)
        {
            var gapThresholdTicks = Math.Max(1, (int)Math.Round(tickRate * 45d));
            var bestGap = 0;
            var bestAfterTick = 0;
            for (var i = 1; i < roundStarts.Count; i++)
            {
                var gap = roundStarts[i] - roundStarts[i - 1];
                if (gap > bestGap)
                {
                    bestGap = gap;
                    bestAfterTick = roundStarts[i];
                }
            }

            if (bestGap >= gapThresholdTicks)
            {
                return bestAfterTick;
            }
        }

        return roundStarts.Min();
    }

    /// <summary>
    /// Marks the first weapon_fire of every trigger pull. Automatic weapons emit one event per
    /// bullet while the logger records a single Mouse1_Down, so only these shots can be paired
    /// with a click. The threshold sits above the slowest full-auto cycle time (~120 ms) and
    /// below a realistic manual tap interval.
    /// </summary>
    private static bool[] MarkTriggerPullStarts(IReadOnlyList<Cs2WeaponFireEvent> fires, double tickRate)
    {
        const double triggerPullGapSeconds = 0.13d;
        var flags = new bool[fires.Count];
        var gapTicks = Math.Max(2, (int)Math.Round(tickRate * triggerPullGapSeconds));

        for (var i = 0; i < fires.Count; i++)
        {
            if (i == 0)
            {
                flags[i] = true;
                continue;
            }

            var previous = fires[i - 1];
            var current = fires[i];
            var sameWeapon = string.Equals(previous.Weapon, current.Weapon, StringComparison.OrdinalIgnoreCase);
            flags[i] = !sameWeapon || current.Tick!.Value - previous.Tick!.Value > gapTicks;
        }

        return flags;
    }

    internal sealed record MouseLogData(
        long StopwatchFrequency,
        long QpcStart,
        Guid SessionGuid,
        List<long> LeftClickQpcs,
        long? EpochStartMs,
        long? EpochEndMs);

    internal static MouseLogData ReadMouseLog(string path)
    {
        var log = MouseLogReader.Read(path);
        var epochStartMs = log.EpochStartMs;
        var epochEndMs = epochStartMs;
        var leftClicks = new List<long>();
        foreach (var frame in log.Frames)
        {
            if (log.Version >= 3 && frame.EpochMs > 0)
            {
                epochEndMs = frame.EpochMs;
                epochStartMs ??= frame.EpochMs;
            }

            if ((frame.ButtonFlags & RawInputInterop.RI_MOUSE_LEFT_BUTTON_DOWN) != 0)
            {
                leftClicks.Add(frame.TimestampQpc);
            }
        }

        return new MouseLogData(log.StopwatchFrequency, log.QpcStart, log.SessionGuid, leftClicks, epochStartMs, epochEndMs);
    }

    internal static List<KeyboardFrame> ReadKeyboardLog(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new List<KeyboardFrame>();
        }

        using var file = File.OpenRead(path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        var result = new List<KeyboardFrame>();
        var headerSkipped = false;
        while (!reader.EndOfStream)
        {
            var line = reader.ReadLine();
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (!headerSkipped)
            {
                headerSkipped = true;
                continue;
            }

            var parts = line.Split(',');
            if (parts.Length < 3)
            {
                continue;
            }

            if (!long.TryParse(parts[0], out var qpc) ||
                !ushort.TryParse(parts[1], out var vkey) ||
                !byte.TryParse(parts[2], out var state))
            {
                continue;
            }

            result.Add(new KeyboardFrame(qpc, vkey, state));
        }

        return result;
    }

    /// <summary>
    /// Prefer server tick rate from parsed demo metadata; default 64 Hz.
    /// </summary>
    private static double ResolveDemoTickRate(Cs2DemoParseResult parsed)
    {
        if (parsed.TickRate is double headerTr && headerTr >= 32d && headerTr <= 128d)
        {
            return headerTr;
        }

        if (parsed.PlaybackTicks.HasValue &&
            parsed.PlaybackTimeSeconds.HasValue &&
            parsed.PlaybackTimeSeconds.Value > 0.01)
        {
            var tr = parsed.PlaybackTicks.Value / parsed.PlaybackTimeSeconds.Value;
            if (tr is >= 32d and <= 128d)
            {
                return tr;
            }
        }

        return 64d;
    }

    /// <summary>
    /// Calibration-shot anchor: first post-warmup trigger-pull fire tick ↔ Mouse1_Down QPC.
    /// Slope stays nominal (QPC/tick from demo tick rate) so the offset story stays explainable;
    /// multi-shot matching later validates residuals/drift (gates may fail without throwing).
    /// Candidate calibration clicks are scored by how many later fires they explain.
    /// </summary>
    private static FusionModel BuildCalibrationAnchoredModel(
        IReadOnlyList<Cs2WeaponFireEvent> weaponFires,
        IReadOnlyList<long> clickQpcs,
        long stopwatchFrequency,
        double tickRate,
        long qpcStart)
    {
        var nominalQpcPerTick = stopwatchFrequency / tickRate;
        if (weaponFires.Count == 0 || clickQpcs.Count == 0)
        {
            throw new InvalidOperationException(
                "Brak strzałów lub kliknięć do kalibracji synchronizacji.");
        }

        var fireTicks = weaponFires.Select(x => x.Tick!.Value).ToList();
        var calibrationTick = fireTicks[0];
        var tick0 = calibrationTick;

        var minStartIdx = 0;
        if (qpcStart > 0)
        {
            while (minStartIdx < clickQpcs.Count && clickQpcs[minStartIdx] < qpcStart)
            {
                minStartIdx++;
            }
        }

        if (minStartIdx >= clickQpcs.Count)
        {
            minStartIdx = 0;
        }

        const double calWindowMs = 450d;
        var calWindowQpc = (long)Math.Round(stopwatchFrequency * (calWindowMs / 1000d));
        var maxStart = Math.Min(
            clickQpcs.Count - 1,
            Math.Max(minStartIdx + 1200, minStartIdx + fireTicks.Count * 30));

        var bestScore = -1;
        var bestTotalAbs = long.MaxValue;
        long bestCalibrationClickQpc = clickQpcs[minStartIdx];

        for (var startIdx = minStartIdx; startIdx <= maxStart; startIdx++)
        {
            // Candidate: this Mouse1_Down is the calibration click for the first fire.
            var calibrationClickQpc = clickQpcs[startIdx];
            var qpc0 = calibrationClickQpc;
            var (score, pairs) = SimulateForwardMatching(
                fireTicks,
                clickQpcs,
                tick0,
                qpc0,
                nominalQpcPerTick,
                calWindowQpc);

            long totalAbs = 0;
            foreach (var (t, q) in pairs)
            {
                var pred = qpc0 + (long)Math.Round((t - tick0) * nominalQpcPerTick);
                totalAbs += Math.Abs(q - pred);
            }

            if (score > bestScore || (score == bestScore && score > 0 && totalAbs < bestTotalAbs))
            {
                bestScore = score;
                bestTotalAbs = totalAbs;
                bestCalibrationClickQpc = calibrationClickQpc;
            }
        }

        if (bestScore < 1)
        {
            throw new InvalidOperationException(
                $"Nie udało się ustalić calibration shot (first fire tick={calibrationTick}). " +
                $"TickRate={tickRate:F1} Hz, kliknięć={clickQpcs.Count}, strzałów-kotwic={fireTicks.Count}. " +
                "Sprawdź SteamID, parę plików demo/log oraz czy pierwszy strzał kalibracyjny jest w logu.");
        }

        return new FusionModel(
            Tick0: tick0,
            Qpc0: bestCalibrationClickQpc,
            QpcPerTick: nominalQpcPerTick,
            CalibrationTick: calibrationTick,
            CalibrationClickQpc: bestCalibrationClickQpc);
    }

    private static (int score, List<(int Tick, long Qpc)> pairs) SimulateForwardMatching(
        IReadOnlyList<int> fireTicks,
        IReadOnlyList<long> clickQpcs,
        int tick0,
        long qpc0,
        double qpcPerTick,
        long windowQpc)
    {
        var pairs = new List<(int Tick, long Qpc)>(fireTicks.Count);
        var nextClickIndex = 0;
        var score = 0;
        foreach (var tick in fireTicks)
        {
            var predicted = qpc0 + (long)Math.Round((tick - tick0) * qpcPerTick);
            var idx = FindNearestForwardIndexWithinWindow(clickQpcs, predicted, nextClickIndex, windowQpc);
            if (idx.HasValue)
            {
                score++;
                var i = idx.Value;
                pairs.Add((tick, clickQpcs[i]));
                nextClickIndex = i + 1;
            }
        }

        return (score, pairs);
    }

    private static int? FindNearestForwardIndexWithinWindow(
        IReadOnlyList<long> values,
        long target,
        int minIndex,
        long maxAbsDeltaQpc)
    {
        if (values.Count == 0 || minIndex >= values.Count)
        {
            return null;
        }

        var lo = Math.Max(0, minIndex);
        var hi = values.Count - 1;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) / 2);
            if (values[mid] < target)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        var candidates = new List<int>(capacity: 3) { lo };
        if (lo - 1 >= minIndex)
        {
            candidates.Add(lo - 1);
        }

        var bestIndex = -1;
        var bestAbsDelta = long.MaxValue;
        foreach (var idx in candidates)
        {
            if (idx < minIndex || idx >= values.Count)
            {
                continue;
            }

            var absDelta = Math.Abs(values[idx] - target);
            if (absDelta <= maxAbsDeltaQpc && absDelta < bestAbsDelta)
            {
                bestAbsDelta = absDelta;
                bestIndex = idx;
            }
        }

        return bestIndex >= 0 ? bestIndex : null;
    }

    private static KeyboardWindowStats BuildKeyboardWindowStats(
        IReadOnlyList<KeyboardFrame> keyboardFrames,
        long clickQpc,
        long stopwatchFrequency)
    {
        if (keyboardFrames.Count == 0)
        {
            return new KeyboardWindowStats(0, 0, 0, 0, 0);
        }

        var halfWindowQpc = (long)(stopwatchFrequency * 0.15);
        var from = clickQpc - halfWindowQpc;
        var to = clickQpc + halfWindowQpc;
        var total = 0;
        var keyDown = 0;
        var keyUp = 0;
        var wasdDown = 0;
        var uniqueVkeys = new HashSet<ushort>();
        foreach (var frame in keyboardFrames)
        {
            if (frame.TimestampQpc < from || frame.TimestampQpc > to)
            {
                continue;
            }

            total++;
            uniqueVkeys.Add(frame.VKey);
            if (frame.State == 1)
            {
                keyDown++;
                if (frame.VKey is 0x57 or 0x41 or 0x53 or 0x44)
                {
                    wasdDown++;
                }
            }
            else
            {
                keyUp++;
            }
        }

        return new KeyboardWindowStats(total, keyDown, keyUp, wasdDown, uniqueVkeys.Count);
    }
}

internal sealed record Cs2FusionResult(
    string ParsedDemoJsonPath,
    string MouseLogPath,
    string? KeyboardLogPath,
    DateTimeOffset CreatedAtUtc,
    long MouseStopwatchFrequency,
    Guid MouseSessionGuid,
    ulong? LocalPlayerSteamId,
    ulong? AutoDetectedSteamId,
    string? MapName,
    int RoundsDetected,
    int SyncStartTick,
    double DemoTickRate,
    int Tick0,
    long Qpc0,
    double QpcPerTick,
    string MatchingMode,
    double MatchWindowMs,
    int PairCount,
    int TriggerPullCount,
    int MatchedPairCount,
    int UnmatchedPairCount,
    double MatchCoveragePercent,
    string? SyncQualityWarning,
    IReadOnlyList<FusedShotPair> Pairs,
    int? MatchStartTick = null,
    SyncQualityReport? SyncReport = null,
    bool SyncPassed = false,
    bool ExcludedFromRt = true,
    int? CalibrationTick = null,
    long? CalibrationClickQpc = null,
    string? CalibrationWeapon = null,
    int NonGunFireCount = 0,
    int RateLimitedPullCount = 0,
    int? LocalPlayerUserId = null,
    string? LocalPlayerName = null,
    LocalPlayerCrossCheck? LocalPlayerCrossCheck = null,
    int? MatchStartTickRaw = null,
    string? MatchStartSource = null);

/// <summary>
/// Local player key. UserId is preferred (bots have no SteamID); SteamId covers older parser JSON.
/// </summary>
internal sealed record LocalPlayerIdentity(int? UserId, ulong? SteamId, string? Name)
{
    public bool IsUnresolved => !UserId.HasValue && !SteamId.HasValue;

    /// <summary>An unresolved identity matches everyone (single-player demos without IDs).</summary>
    public bool Matches(int? userId, ulong? steamId)
    {
        if (UserId.HasValue && userId.HasValue)
        {
            return UserId.Value == userId.Value;
        }

        if (SteamId.HasValue)
        {
            return steamId == SteamId.Value;
        }

        return !UserId.HasValue;
    }

    public bool SameAs(LocalPlayerIdentity other) =>
        UserId.HasValue && other.UserId.HasValue
            ? UserId == other.UserId
            : SteamId.HasValue && SteamId == other.SteamId;

    public string Describe() =>
        $"{Name ?? "?"} (UserId {UserId?.ToString() ?? "-"}, SteamID {SteamId?.ToString() ?? "-"})";
}

internal sealed record LocalPlayerCandidateScore(
    LocalPlayerIdentity Player,
    int GunFireCount,
    int PullCount,
    int MatchedPullsWithinTolerance,
    double? MedianAbsResidualMs);

internal sealed record LocalPlayerCrossCheck(
    ulong? ConfiguredSteamId,
    int? ConfiguredUserId,
    int? SelectedUserId,
    ulong? SelectedSteamId,
    string? SelectedName,
    string SelectionSource,
    int? BestMatchUserId,
    ulong? BestMatchSteamId,
    string? BestMatchName,
    bool Agrees,
    string? Warning,
    IReadOnlyList<LocalPlayerCandidateScore> Candidates);

internal sealed record FusedShotPair(
    int Tick,
    string? PlayerName,
    ulong? SteamId,
    string? Weapon,
    long PredictedClickQpc,
    long? NearestClickQpc,
    double? ClickDeltaMs,
    KeyboardWindowStats KeyboardWindow,
    string MatchStatus,
    bool IsTriggerPullStart,
    int BurstIndex,
    int ShotIndexInBurst,
    int RoundIndex,
    int? TicksSinceRoundStart,
    double? PlayerX,
    double? PlayerY,
    double? PlayerZ,
    double? Pitch,
    double? Yaw,
    double? VelocityX,
    double? VelocityY,
    bool? IsDucking,
    bool? IsWalking,
    FusedHitResult? HitResult,
    bool IsFlashed,
    int? UserId = null);

internal sealed record FusedHitResult(
    string? VictimName,
    ulong? VictimSteamId,
    int? HitGroup,
    int? Damage,
    bool IsKill,
    bool IsHeadshot,
    int? VictimUserId = null);

internal sealed record KeyboardWindowStats(
    int TotalEvents,
    int KeyDownEvents,
    int KeyUpEvents,
    int MovementKeyDownEvents,
    int UniqueVKeys);

internal sealed record FusionModel(
    int Tick0,
    long Qpc0,
    double QpcPerTick,
    int CalibrationTick,
    long CalibrationClickQpc);
