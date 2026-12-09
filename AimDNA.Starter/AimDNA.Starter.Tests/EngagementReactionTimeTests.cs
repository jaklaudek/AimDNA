using AimDNA.Starter;
using Xunit;

namespace AimDNA.Starter.Tests;

public class EngagementReactionTimeTests
{
    [Fact]
    public void SimultaneousOnsetsFormOneEngagementWithOneSample()
    {
        // v3 tick 10088: two enemies spotted at once; second AK tap must not become a second "reaction".
        var onsets = new[]
        {
            new SpottedOnsetTimed(10088, null, 1000, 3),
            new SpottedOnsetTimed(10088, null, 1000, 4)
        };
        var clicks = new[] { 1373d, 1705d };

        var result = ReactionTimeCalculator.ComputeEngagements(onsets, clicks);

        Assert.Equal(1, result.EngagementCount);
        Assert.Equal(1, result.AcceptedCount);
        Assert.Equal(373d, result.MeanAcceptedReactionTimeMs!.Value, 6);
        Assert.Equal(ReactionTimeCalculator.EngagementFollowUp, result.Samples[1].Disposition);
        Assert.Null(result.Samples[1].ReactionTimeMs);
        Assert.Equal(1, result.Samples[1].EngagementId);
    }

    [Fact]
    public void RespottedEnemyDoesNotOpenNewEngagement()
    {
        var onsets = new[]
        {
            new SpottedOnsetTimed(100, null, 1000, 3),
            // Same enemy lost at 2400 ms, spotted again 600 ms later.
            new SpottedOnsetTimed(300, null, 3000, 3, LastSeenTimeMs: 2400)
        };
        var clicks = new[] { 1300d, 3200d };

        var result = ReactionTimeCalculator.ComputeEngagements(onsets, clicks);

        Assert.Equal(1, result.EngagementCount);
        Assert.Equal("accepted", result.Samples[0].Disposition);
        Assert.Equal(ReactionTimeCalculator.Respot, result.Samples[1].Disposition);
        Assert.Null(result.Samples[1].EngagementId);
    }

    [Fact]
    public void EnemyLostLongerThanMergeGapOpensNewEngagement()
    {
        var onsets = new[]
        {
            new SpottedOnsetTimed(100, null, 1000, 3),
            new SpottedOnsetTimed(600, null, 9000, 3, LastSeenTimeMs: 2000)
        };
        var clicks = new[] { 1300d, 9250d };

        var result = ReactionTimeCalculator.ComputeEngagements(onsets, clicks);

        Assert.Equal(2, result.EngagementCount);
        Assert.Equal(2, result.AcceptedCount);
    }

    [Fact]
    public void FirstGunClickSkipsKnifeAndPostDemoClicks()
    {
        var onsets = new[] { new SpottedOnsetTimed(100, null, 1000, 3) };
        var clicks = new[] { 1100d, 1400d };
        var excluded = new Dictionary<double, string> { [1100d] = RtClickFilter.NonGun };

        var result = ReactionTimeCalculator.ComputeEngagements(onsets, clicks, excludedClickReasonsMs: excluded);

        Assert.Equal("accepted", result.Samples[0].Disposition);
        Assert.Equal(400d, result.Samples[0].ReactionTimeMs!.Value, 6);
    }

    [Fact]
    public void LateOnsetOfOtherEnemyOutsideWindowIsOwnEngagement()
    {
        // Stale engagement (reject, click not consumed) followed by a new enemy 140 ms before the shot.
        var onsets = new[]
        {
            new SpottedOnsetTimed(13436, null, 0, 5),
            new SpottedOnsetTimed(14064, null, 9812, 6)
        };
        var clicks = new[] { 9952d };

        var result = ReactionTimeCalculator.ComputeEngagements(onsets, clicks);

        Assert.Equal(2, result.EngagementCount);
        Assert.Equal("reject", result.Samples[0].Disposition);
        Assert.Equal("accepted", result.Samples[1].Disposition);
    }

    [Fact]
    public void NoGunClickLeftIsTaggedNoClick()
    {
        var onsets = new[] { new SpottedOnsetTimed(100, null, 1000, 3) };

        var result = ReactionTimeCalculator.ComputeEngagements(onsets, Array.Empty<double>());

        Assert.Equal(ReactionTimeCalculator.NoClick, result.Samples.Single().Disposition);
        Assert.Equal(0, result.AcceptedCount + result.RejectCount + result.AnticipationCount);
    }

    [Fact]
    public void FindSpottedOnsets_RecordsLastSeenTickOfRespottedEnemy()
    {
        var samples = new List<Cs2PlayerStateSample>
        {
            Sample(10, [7]),
            Sample(20, [7]),
            Sample(30, []),
            Sample(40, [7])
        };

        var onsets = ReactionTimeCalculator.FindSpottedOnsets(samples);

        Assert.Equal(2, onsets.Count);
        Assert.Null(onsets[0].LastSeenTick);
        Assert.Equal(20, onsets[1].LastSeenTick);
    }

    private static Cs2PlayerStateSample Sample(int tick, int[] spottedUserIds) =>
        new(
            Tick: tick, PlayerName: "P", SteamId: 999, X: 0, Y: 0, Z: 0, Pitch: 0, Yaw: 0,
            VelocityX: 0, VelocityY: 0, IsDucking: false, IsWalking: false,
            SpottedEnemyUserIds: spottedUserIds);
}
