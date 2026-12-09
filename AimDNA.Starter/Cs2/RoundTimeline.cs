namespace AimDNA.Starter;

/// <summary>
/// One live round: [StartTick, FreezeEndTick) is freeze time (buying), [FreezeEndTick, EndTick] the played round,
/// (EndTick, NextStartTick) the post-round. Freeze end comes from the parser's economy snapshots
/// (<c>RoundFreezetimeEnd</c>), round end from <c>RoundEndEvents</c>; either may be missing in older JSON.
/// </summary>
internal sealed record RoundPhase(int RoundIndex, int StartTick, int? FreezeEndTick, int? EndTick, int NextStartTick)
{
    public const string FreezeTime = "freeze_time";
    public const string RoundLive = "round_live";
    public const string PostRound = "post_round";

    public string PhaseAt(double tick) =>
        FreezeEndTick is int fe && tick < fe ? FreezeTime
        : EndTick is int e && tick > e ? PostRound
        : RoundLive;
}

internal static class RoundTimeline
{
    public static IReadOnlyList<RoundPhase> Build(MatchInputs inputs)
    {
        var starts = inputs.LiveRoundStarts;
        var (_, liveEnd) = inputs.LiveWindow;
        var freezeEnds = (inputs.Demo.EconomySnapshots ?? Array.Empty<Cs2EconomySnapshot>())
            .Where(s => s.Tick.HasValue).Select(s => s.Tick!.Value).OrderBy(t => t).ToList();
        var roundEnds = (inputs.Demo.RoundEndEvents ?? Array.Empty<Cs2RoundEndEvent>())
            .Where(e => e.Tick.HasValue).Select(e => e.Tick!.Value).OrderBy(t => t).ToList();

        var result = new List<RoundPhase>();
        for (var i = 0; i < starts.Count; i++)
        {
            var start = starts[i];
            var next = i + 1 < starts.Count ? starts[i + 1] : Math.Max(start, liveEnd) + 1;
            int? freezeEnd = freezeEnds.Where(t => t >= start && t < next).Select(t => (int?)t).FirstOrDefault();
            var playFrom = freezeEnd ?? start;
            int? end = roundEnds.Where(t => t >= playFrom && t < next).Select(t => (int?)t).FirstOrDefault();
            result.Add(new RoundPhase(i + 1, start, freezeEnd, end, next));
        }

        return result;
    }

    public static RoundPhase? RoundAt(IReadOnlyList<RoundPhase> rounds, double tick) =>
        rounds.LastOrDefault(r => r.StartTick <= tick && tick < r.NextStartTick);
}
