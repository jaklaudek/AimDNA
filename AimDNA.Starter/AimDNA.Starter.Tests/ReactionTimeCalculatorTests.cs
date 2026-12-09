using AimDNA.Starter;
using Xunit;

namespace AimDNA.Starter.Tests;

public class ReactionTimeCalculatorTests
{
    [Fact]
    public void Compute_TagsAnticipationAcceptedAndReject()
    {
        var onsets = new List<SpottedOnsetTimed>
        {
            new(OnsetTick: 100, EnemySteamId: 1, OnsetTimeMs: 1000),
            new(OnsetTick: 200, EnemySteamId: 2, OnsetTimeMs: 2000),
            new(OnsetTick: 300, EnemySteamId: 3, OnsetTimeMs: 3000)
        };

        // Click after each onset: 50 ms (anticipation), 250 ms (accepted), 1500 ms (reject).
        var clicks = new List<double> { 1050, 2250, 4500 };

        var result = ReactionTimeCalculator.Compute(onsets, clicks);

        Assert.Equal(1, result.AnticipationCount);
        Assert.Equal(1, result.AcceptedCount);
        Assert.Equal(1, result.RejectCount);
        Assert.Equal(250d, result.MeanAcceptedReactionTimeMs);
        Assert.Contains(result.Samples, s => s.Disposition == "anticipation" && s.ReactionTimeMs == 50);
        Assert.Contains(result.Samples, s => s.Disposition == "accepted" && s.ReactionTimeMs == 250);
        Assert.Contains(result.Samples, s => s.Disposition == "reject" && s.ReactionTimeMs == 1500);
        Assert.Contains("HasSpotted only", result.LimitationsNote);
    }

    [Fact]
    public void FindSpottedOnsets_DetectsRisingEdgesOnly()
    {
        var samples = new List<Cs2PlayerStateSample>
        {
            MakeSample(10, []),
            MakeSample(20, [111]),
            MakeSample(30, [111]),
            MakeSample(40, [111, 222]),
            MakeSample(50, [222])
        };

        var onsets = ReactionTimeCalculator.FindSpottedOnsets(samples);

        Assert.Equal(2, onsets.Count);
        Assert.Equal((20, 111UL), (onsets[0].Tick, onsets[0].EnemySteamId));
        Assert.Equal((40, 222UL), (onsets[1].Tick, onsets[1].EnemySteamId));
    }

    private static Cs2PlayerStateSample MakeSample(int tick, ulong[] spotted) =>
        new(
            Tick: tick,
            PlayerName: "P",
            SteamId: 999,
            X: 0,
            Y: 0,
            Z: 0,
            Pitch: 0,
            Yaw: 0,
            VelocityX: 0,
            VelocityY: 0,
            IsDucking: false,
            IsWalking: false,
            SpottedEnemySteamIds: spotted,
            HasSpottedAnyEnemy: spotted.Length > 0);
}
