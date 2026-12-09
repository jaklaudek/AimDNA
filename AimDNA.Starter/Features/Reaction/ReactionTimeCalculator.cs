namespace AimDNA.Starter;

/// <summary>
/// Visual reaction time v1: Mouse1_Down − first tick where target HasSpotted (no FOV).
/// FOV (config 106°×74°) is reserved for iteration 2 — do not filter here.
/// </summary>
internal static class ReactionTimeCalculator
{
    public const double AnticipationThresholdMs = 120d;
    public const double RejectThresholdMs = 1000d;

    /// <summary>
    /// Rising-edge onset: first sample tick where an enemy appears in the spotted set.
    /// Uses SpottedEnemyUserIds (bots included) when the parser provides it, otherwise
    /// SpottedEnemySteamIds (older JSON, humans only).
    /// </summary>
    public static IReadOnlyList<SpottedOnset> FindSpottedOnsets(
        IReadOnlyList<Cs2PlayerStateSample> localPlayerSamplesSortedByTick,
        ulong? onlyEnemySteamId = null,
        IReadOnlyDictionary<int, ulong>? steamIdByUserId = null)
    {
        var onsets = new List<SpottedOnset>();
        var previouslySpotted = new HashSet<(int? UserId, ulong? SteamId)>();
        var lastSeenTick = new Dictionary<(int? UserId, ulong? SteamId), int>();

        foreach (var sample in localPlayerSamplesSortedByTick)
        {
            if (!sample.Tick.HasValue)
            {
                continue;
            }

            var tick = sample.Tick.Value;
            var current = sample.SpottedEnemyUserIds is { } userIds
                ? userIds
                    .Select(uid => ((int?)uid, steamIdByUserId is not null && steamIdByUserId.TryGetValue(uid, out var sid) ? (ulong?)sid : null))
                    .ToHashSet()
                : (sample.SpottedEnemySteamIds ?? Array.Empty<ulong>())
                    .Select(sid => ((int?)null, (ulong?)sid))
                    .ToHashSet();
            foreach (var enemy in current)
            {
                if (onlyEnemySteamId.HasValue && enemy.Item2 != onlyEnemySteamId.Value)
                {
                    continue;
                }

                if (!previouslySpotted.Contains(enemy))
                {
                    int? lastSeen = lastSeenTick.TryGetValue(enemy, out var seen) ? seen : null;
                    onsets.Add(new SpottedOnset(tick, enemy.Item2, enemy.Item1, lastSeen));
                }
            }

            foreach (var enemy in current)
            {
                lastSeenTick[enemy] = tick;
            }

            previouslySpotted = current;
        }

        return onsets;
    }

    /// <summary>
    /// Pairs each spotted onset with the next Mouse1_Down after the onset time (same time base, ms).
    /// Applies anticipation / reject tags; mean RT uses only Accepted samples. A rejected onset
    /// (next click beyond <paramref name="rejectThresholdMs"/>) leaves that click for later onsets. A click listed in
    /// <paramref name="rateLimitedClickTimesMs"/> is still consumed but tagged "rate_limited"
    /// instead of yielding an RT value (cycle-limited spam is not a reaction). Likewise a click in
    /// <paramref name="excludedClickReasonsMs"/> is consumed and tagged with its reason
    /// (see <see cref="RtClickFilter"/>).
    /// </summary>
    public static ReactionTimeResult Compute(
        IReadOnlyList<SpottedOnsetTimed> onsetsTimedMs,
        IReadOnlyList<double> mouse1DownTimesMs,
        double anticipationThresholdMs = AnticipationThresholdMs,
        double rejectThresholdMs = RejectThresholdMs,
        IReadOnlySet<double>? rateLimitedClickTimesMs = null,
        IReadOnlyDictionary<double, string>? excludedClickReasonsMs = null)
    {
        var samples = new List<ReactionTimeSample>();
        var nextClickIndex = 0;
        var orderedClicks = mouse1DownTimesMs.OrderBy(x => x).ToList();
        var orderedOnsets = onsetsTimedMs.OrderBy(x => x.OnsetTimeMs).ToList();

        foreach (var onset in orderedOnsets)
        {
            while (nextClickIndex < orderedClicks.Count &&
                   orderedClicks[nextClickIndex] < onset.OnsetTimeMs)
            {
                nextClickIndex++;
            }

            if (nextClickIndex >= orderedClicks.Count)
            {
                break;
            }

            var clickMs = orderedClicks[nextClickIndex];
            var rtMs = clickMs - onset.OnsetTimeMs;

            string disposition;
            if (rtMs > rejectThresholdMs)
            {
                // A stale onset must not steal the click from a later onset that it actually answers.
                disposition = "reject";
            }
            else
            {
                nextClickIndex++;
                disposition = ClassifyConsumedClick(clickMs, rtMs, anticipationThresholdMs, rateLimitedClickTimesMs, excludedClickReasonsMs);
            }

            samples.Add(new ReactionTimeSample(
                EnemySteamId: onset.EnemySteamId,
                SpottedOnsetTick: onset.OnsetTick,
                SpottedOnsetTimeMs: onset.OnsetTimeMs,
                Mouse1DownTimeMs: clickMs,
                ReactionTimeMs: rtMs,
                Disposition: disposition,
                EnemyUserId: onset.EnemyUserId));
        }

        return BuildResult(samples, anticipationThresholdMs, rejectThresholdMs, V1LimitationsNote);
    }

    /// <summary>
    /// RT v2 — one sample per engagement. An onset opens an engagement unless it is a
    /// <c>respot</c> (same enemy last seen ≤ <paramref name="respotMergeMs"/> earlier) or falls within
    /// <paramref name="engagementWindowMs"/> of the open engagement's first onset (<c>engagement_follow_up</c>).
    /// Only the opening onset is paired, with the first gun click after it (clicks tagged
    /// <see cref="RtClickFilter.NonGun"/> / <see cref="RtClickFilter.AfterDemoEnd"/> are skipped);
    /// reject / rate_limited / in_burst / anticipation rules are as in v1.
    /// </summary>
    public static ReactionTimeResult ComputeEngagements(
        IReadOnlyList<SpottedOnsetTimed> onsetsTimedMs,
        IReadOnlyList<double> mouse1DownTimesMs,
        double anticipationThresholdMs = AnticipationThresholdMs,
        double rejectThresholdMs = RejectThresholdMs,
        IReadOnlySet<double>? rateLimitedClickTimesMs = null,
        IReadOnlyDictionary<double, string>? excludedClickReasonsMs = null,
        double engagementWindowMs = EngagementWindowMs,
        double respotMergeMs = RespotMergeMs)
    {
        var gunClicks = mouse1DownTimesMs
            .Where(c => excludedClickReasonsMs is null
                        || !excludedClickReasonsMs.TryGetValue(c, out var r)
                        || (r != RtClickFilter.NonGun && r != RtClickFilter.AfterDemoEnd))
            .OrderBy(x => x)
            .ToList();
        var samples = new List<ReactionTimeSample>();
        var nextClickIndex = 0;
        var engagementCount = 0;
        double? openEngagementStartMs = null;

        foreach (var onset in onsetsTimedMs.OrderBy(x => x.OnsetTimeMs))
        {
            var isRespot = onset.LastSeenTimeMs is double lastSeen && onset.OnsetTimeMs - lastSeen <= respotMergeMs;
            var joinsOpen = openEngagementStartMs is double start && onset.OnsetTimeMs - start <= engagementWindowMs;
            if (joinsOpen || isRespot)
            {
                samples.Add(new ReactionTimeSample(
                    onset.EnemySteamId, onset.OnsetTick, onset.OnsetTimeMs, null, null,
                    joinsOpen ? EngagementFollowUp : Respot, onset.EnemyUserId,
                    joinsOpen ? engagementCount : null, onset.Scoped, onset.ZoomLevel));
                continue;
            }

            engagementCount++;
            openEngagementStartMs = onset.OnsetTimeMs;
            while (nextClickIndex < gunClicks.Count && gunClicks[nextClickIndex] < onset.OnsetTimeMs)
            {
                nextClickIndex++;
            }

            if (nextClickIndex >= gunClicks.Count)
            {
                samples.Add(new ReactionTimeSample(
                    onset.EnemySteamId, onset.OnsetTick, onset.OnsetTimeMs, null, null,
                    NoClick, onset.EnemyUserId, engagementCount, onset.Scoped, onset.ZoomLevel));
                continue;
            }

            var clickMs = gunClicks[nextClickIndex];
            var rtMs = clickMs - onset.OnsetTimeMs;
            string disposition;
            if (rtMs > rejectThresholdMs)
            {
                disposition = "reject";
            }
            else
            {
                nextClickIndex++;
                disposition = ClassifyConsumedClick(clickMs, rtMs, anticipationThresholdMs, rateLimitedClickTimesMs, excludedClickReasonsMs);
            }

            samples.Add(new ReactionTimeSample(
                onset.EnemySteamId, onset.OnsetTick, onset.OnsetTimeMs, clickMs, rtMs,
                disposition, onset.EnemyUserId, engagementCount, onset.Scoped, onset.ZoomLevel));
        }

        return BuildResult(samples, anticipationThresholdMs, rejectThresholdMs, V2LimitationsNote) with
        {
            EngagementCount = engagementCount
        };
    }

    public const double EngagementWindowMs = 1000d;
    public const double RespotMergeMs = 2000d;
    public const string EngagementFollowUp = "engagement_follow_up";
    public const string Respot = "respot";
    public const string NoClick = "no_click";

    private const string V1LimitationsNote =
        "RT v1 uses HasSpotted only (server spotted-by mask). No FOV filter yet; " +
        "iteration 2 will add config FOV 106°×74° (16:9). HasSpotted is not true line-of-sight.";

    private const string V2LimitationsNote =
        "RT v2: one sample per engagement (first onset, first gun click). HasSpotted only (server spotted-by mask), " +
        "no FOV filter yet (config 106°×74° planned). HasSpotted is not true line-of-sight.";

    private static string ClassifyConsumedClick(
        double clickMs,
        double rtMs,
        double anticipationThresholdMs,
        IReadOnlySet<double>? rateLimitedClickTimesMs,
        IReadOnlyDictionary<double, string>? excludedClickReasonsMs)
    {
        if (rateLimitedClickTimesMs is not null && rateLimitedClickTimesMs.Contains(clickMs))
        {
            return "rate_limited";
        }

        if (excludedClickReasonsMs is not null && excludedClickReasonsMs.TryGetValue(clickMs, out var reason))
        {
            return reason;
        }

        return rtMs < anticipationThresholdMs ? "anticipation" : "accepted";
    }

    private static ReactionTimeResult BuildResult(
        List<ReactionTimeSample> samples,
        double anticipationThresholdMs,
        double rejectThresholdMs,
        string limitationsNote)
    {
        var accepted = samples.Where(s => s.Disposition == "accepted").Select(s => s.ReactionTimeMs!.Value).ToList();
        var anticipationCount = samples.Count(s => s.Disposition == "anticipation");
        var rejectCount = samples.Count(s => s.Disposition == "reject");

        return new ReactionTimeResult(
            Samples: samples,
            AcceptedCount: accepted.Count,
            AnticipationCount: anticipationCount,
            RejectCount: rejectCount,
            MeanAcceptedReactionTimeMs: accepted.Count == 0 ? null : accepted.Average(),
            MedianAcceptedReactionTimeMs: accepted.Count == 0 ? null : Median(accepted),
            AnticipationThresholdMs: anticipationThresholdMs,
            RejectThresholdMs: rejectThresholdMs,
            LimitationsNote: limitationsNote,
            RateLimitedCount: samples.Count(s => s.Disposition == "rate_limited"),
            ExcludedClickCounts: samples
                .Where(s => RtClickFilter.Reasons.Contains(s.Disposition))
                .GroupBy(s => s.Disposition)
                .ToDictionary(g => g.Key, g => g.Count()),
            ScopedAcceptedCount: samples.Count(s => s.Disposition == "accepted" && s.Scoped),
            MedianAcceptedScopedMs: MedianOrNull(samples.Where(s => s.Disposition == "accepted" && s.Scoped)),
            MedianAcceptedUnscopedMs: MedianOrNull(samples.Where(s => s.Disposition == "accepted" && !s.Scoped)));
    }

    private static double? MedianOrNull(IEnumerable<ReactionTimeSample> accepted)
    {
        var values = accepted.Select(s => s.ReactionTimeMs!.Value).ToList();
        return values.Count == 0 ? null : Median(values);
    }

    private static double Median(IReadOnlyList<double> values)
    {
        var sorted = values.OrderBy(x => x).ToList();
        var mid = sorted.Count / 2;
        if (sorted.Count % 2 == 0)
        {
            return (sorted[mid - 1] + sorted[mid]) / 2d;
        }

        return sorted[mid];
    }
}

/// <param name="LastSeenTick">Last sample tick this enemy was spotted before this onset (null = first sighting).</param>
internal readonly record struct SpottedOnset(int Tick, ulong? EnemySteamId, int? EnemyUserId = null, int? LastSeenTick = null);

internal readonly record struct SpottedOnsetTimed(
    int OnsetTick,
    ulong? EnemySteamId,
    double OnsetTimeMs,
    int? EnemyUserId = null,
    double? LastSeenTimeMs = null,
    bool Scoped = false,
    int? ZoomLevel = null);

/// <summary>Click / RT are null for onsets that are not paired (RT v2 follow-ups, respots, no click).</summary>
internal sealed record ReactionTimeSample(
    ulong? EnemySteamId,
    int SpottedOnsetTick,
    double SpottedOnsetTimeMs,
    double? Mouse1DownTimeMs,
    double? ReactionTimeMs,
    string Disposition,
    int? EnemyUserId = null,
    int? EngagementId = null,
    bool Scoped = false,
    int? ZoomLevel = null);

internal sealed record ReactionTimeResult(
    IReadOnlyList<ReactionTimeSample> Samples,
    int AcceptedCount,
    int AnticipationCount,
    int RejectCount,
    double? MeanAcceptedReactionTimeMs,
    double? MedianAcceptedReactionTimeMs,
    double AnticipationThresholdMs,
    double RejectThresholdMs,
    string LimitationsNote,
    int RateLimitedCount = 0,
    IReadOnlyDictionary<string, int>? ExcludedClickCounts = null,
    int? EngagementCount = null,
    /// <summary>Accepted samples whose onset happened while scoped (scope-FOV onset), and their median RT.</summary>
    int ScopedAcceptedCount = 0,
    double? MedianAcceptedScopedMs = null,
    double? MedianAcceptedUnscopedMs = null);

/// <summary>
/// Mouse1_Down presses that cannot be a visual reaction shot, tagged before RT pairing:
/// <list type="bullet">
/// <item><c>after_demo_end</c> — click maps past the last demo tick (menus, scoreboard after recording stops).</item>
/// <item><c>non_gun</c> — local active weapon at the click tick is knife / C4 / grenade (no gun shot to react with).</item>
/// <item><c>in_burst</c> — previous Mouse1_Down is less than <see cref="BurstFollowUpGapMs"/> earlier:
/// the player was already firing, so this tap continues that burst rather than answering the new onset.</item>
/// </list>
/// </summary>
internal static class RtClickFilter
{
    public const string AfterDemoEnd = "after_demo_end";
    public const string NonGun = "non_gun";
    public const string InBurst = "in_burst";
    public const double BurstFollowUpGapMs = 250d;

    public static readonly IReadOnlySet<string> Reasons = new HashSet<string> { AfterDemoEnd, NonGun, InBurst };

    /// <param name="clicks">Mouse1_Down times in ms with their demo tick (from the sync model).</param>
    /// <param name="activeWeaponAtTick">Local active weapon at a tick, or null when unknown (click kept).</param>
    public static IReadOnlyDictionary<double, string> Classify(
        IReadOnlyList<(double TimeMs, double Tick)> clicks,
        int? demoEndTick,
        Func<int, string?> activeWeaponAtTick,
        double burstFollowUpGapMs = BurstFollowUpGapMs)
    {
        var reasons = new Dictionary<double, string>();
        var ordered = clicks.OrderBy(c => c.TimeMs).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            var (timeMs, tick) = ordered[i];
            if (demoEndTick is int end && tick > end)
            {
                reasons[timeMs] = AfterDemoEnd;
                continue;
            }

            var weapon = activeWeaponAtTick((int)Math.Floor(tick));
            if (!string.IsNullOrWhiteSpace(weapon) && !WeaponClassifier.IsClickFiredGun(weapon)
                && !weapon.Contains("unknown", StringComparison.OrdinalIgnoreCase))
            {
                reasons[timeMs] = NonGun;
                continue;
            }

            if (i > 0 && timeMs - ordered[i - 1].TimeMs < burstFollowUpGapMs)
            {
                reasons[timeMs] = InBurst;
            }
        }

        return reasons;
    }
}
