using AimDNA.Starter;
using Xunit;

namespace AimDNA.Starter.Tests;

public class RoundAndRtClickFilterTests
{
    private const double TickRate = 64d;

    [Fact]
    public void LiveRoundStarts_KeepRoundOneWhenSyncStartsAtEndOfFreezeTime()
    {
        // v3: round 1 round_start at tick 0, match_started announce at tick 90, final round_start 79 ticks before demo end.
        var starts = new[] { 0, 3892, 7841, 10663, 17003, 20313 };

        var live = Cs2FusionService.SelectLiveRoundStarts(starts, syncStartTick: 90, demoEndTick: 20392, TickRate);

        Assert.Equal(new[] { 0, 3892, 7841, 10663, 17003 }, live);
    }

    [Fact]
    public void LiveRoundStarts_DropWarmupRoundStartLongBeforeSync()
    {
        var starts = new[] { 100, 9000, 9100 };

        var live = Cs2FusionService.SelectLiveRoundStarts(starts, syncStartTick: 9050, demoEndTick: 50000, TickRate);

        Assert.Equal(new[] { 9000, 9100 }, live);
    }

    [Fact]
    public void LiveRoundStarts_KeepTrailingRoundWithPlayableTime()
    {
        var starts = new[] { 0, 3000 };

        var live = Cs2FusionService.SelectLiveRoundStarts(starts, syncStartTick: 0, demoEndTick: 3000 + 64 * 10, TickRate);

        Assert.Equal(new[] { 0, 3000 }, live);
    }

    [Fact]
    public void ClickFilter_TagsPostDemoNonGunAndBurstFollowUps()
    {
        var clicks = new List<(double TimeMs, double Tick)>
        {
            (1000, 64),    // gun, isolated
            (1100, 70.4),  // 100 ms after previous -> in_burst
            (3000, 192),   // knife out
            (5000, 320),   // C4 out
            (7000, 448),   // unknown weapon -> kept
            (9000, 2100)   // after demo end (2000)
        };
        string? Weapon(int tick) => tick switch
        {
            < 150 => "weapon_ak47",
            < 300 => "weapon_knife",
            < 400 => "weapon_c4",
            _ => "weapon_unknown"
        };

        var reasons = RtClickFilter.Classify(clicks, demoEndTick: 2000, Weapon);

        Assert.False(reasons.ContainsKey(1000));
        Assert.Equal(RtClickFilter.InBurst, reasons[1100]);
        Assert.Equal(RtClickFilter.NonGun, reasons[3000]);
        Assert.Equal(RtClickFilter.NonGun, reasons[5000]);
        Assert.False(reasons.ContainsKey(7000));
        Assert.Equal(RtClickFilter.AfterDemoEnd, reasons[9000]);
    }

    [Fact]
    public void Compute_RejectedStaleOnsetLeavesClickForLaterOnset()
    {
        // v3 tick 13436 / 14064: the AWP click 140 ms after the second onset was eaten by the first (9.9 s reject).
        var onsets = new[]
        {
            new SpottedOnsetTimed(13436, null, 0, 5),
            new SpottedOnsetTimed(14064, null, 9812, 6)
        };
        var clicks = new[] { 9952d };

        var result = ReactionTimeCalculator.Compute(onsets, clicks);

        Assert.Equal("reject", result.Samples[0].Disposition);
        Assert.Equal("accepted", result.Samples[1].Disposition);
        Assert.Equal(140d, result.Samples[1].ReactionTimeMs!.Value, 6);
    }

    [Fact]
    public void Compute_ConsumesExcludedClickWithoutRtValue()
    {
        var onsets = new[]
        {
            new SpottedOnsetTimed(100, null, 1000, 5),
            new SpottedOnsetTimed(200, null, 2000, 6)
        };
        var clicks = new[] { 1050d, 2300d };
        var excluded = new Dictionary<double, string> { [1050d] = RtClickFilter.InBurst };

        var result = ReactionTimeCalculator.Compute(onsets, clicks, excludedClickReasonsMs: excluded);

        Assert.Equal(RtClickFilter.InBurst, result.Samples[0].Disposition);
        Assert.Equal("accepted", result.Samples[1].Disposition);
        Assert.Equal(1, result.AcceptedCount);
        Assert.Equal(0, result.AnticipationCount);
        Assert.Equal(1, result.ExcludedClickCounts![RtClickFilter.InBurst]);
    }
}
