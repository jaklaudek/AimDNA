using AimDNA.Ingest;

namespace AimDNA.Starter.Tests;

public sealed class TeamEconomyTests
{
    [Theory]
    [InlineData(0, true, "pistol")]
    [InlineData(500, false, "eco")]
    [InlineData(1500, false, "semi_eco")]
    [InlineData(3000, false, "force")]
    [InlineData(4500, false, "full_buy")]
    public void Classify_maps_featureconfig_bands_with_force_label(double eq, bool pistol, string expected) =>
        Assert.Equal(expected, TeamEconomy.ClassifyTeamBuy(eq, pistol));

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1400)]
    [InlineData(2, 1900)]
    [InlineData(3, 2400)]
    [InlineData(4, 2900)]
    [InlineData(5, 3400)]
    [InlineData(8, 3400)]
    public void Loss_bonus_follows_cs2_table(int streak, int bonus) =>
        Assert.Equal(bonus, TeamEconomy.LossBonusAfterLosses(streak));

    [Fact]
    public void Build_classifies_team_buys_and_tracks_loss_bonus_across_rounds()
    {
        // Round 1 pistol; T win → CT streak 1 entering R2 (LB 1400).
        // Round 2 CT eco / T full; T win → CT streak 2 (LB 1900) entering R3.
        // Round 3 CT win → CT streak 0, T streak 1 entering next.
        var snaps = new[]
        {
            Snap(1,
                Players("CounterTerrorist", 800, 0, 5),
                Players("Terrorist", 150, 0, 5)),
            Snap(2,
                Players("CounterTerrorist", 400, 600, 5),
                Players("Terrorist", 800, 4500, 5)),
            Snap(3,
                Players("CounterTerrorist", 200, 4200, 5),
                Players("Terrorist", 3000, 2800, 5)),
        };
        var ends = new[]
        {
            new TeamRoundEnd(1, "Terrorist"),
            new TeamRoundEnd(2, "Terrorist"),
            new TeamRoundEnd(3, "CounterTerrorist"),
        };

        var rows = TeamEconomy.Build(snaps, ends);

        Assert.Equal(3, rows.Count);
        Assert.True(rows[0].IsPistol);
        Assert.Equal(("pistol", "pistol"), (rows[0].CtBuyType, rows[0].TBuyType));
        Assert.Equal((0, 0), (rows[0].CtLossBonus, rows[0].TLossBonus));

        Assert.Equal(("eco", "full_buy"), (rows[1].CtBuyType, rows[1].TBuyType));
        Assert.Equal(1400, rows[1].CtLossBonus);
        Assert.Equal(0, rows[1].TLossBonus);
        Assert.Equal(1, rows[1].CtLossStreak);

        Assert.Equal(("full_buy", "force"), (rows[2].CtBuyType, rows[2].TBuyType));
        Assert.Equal(1900, rows[2].CtLossBonus);
        Assert.Equal(2, rows[2].CtLossStreak);
        Assert.Equal(0, rows[2].TLossBonus);
    }

    [Fact]
    public void Build_resets_loss_streak_on_pistol_rounds()
    {
        var snaps = new List<TeamEconomySnapshot>();
        var ends = new List<TeamRoundEnd>();
        for (var r = 1; r <= 13; r++)
        {
            snaps.Add(Snap(r,
                Players("CounterTerrorist", 1000, 4000, 5),
                Players("Terrorist", 1000, 4000, 5)));
            // CT loses every round in first half → streak grows, then pistol R13 resets.
            ends.Add(new TeamRoundEnd(r, r < 13 ? "Terrorist" : "CounterTerrorist"));
        }

        var rows = TeamEconomy.Build(snaps, ends);
        Assert.Equal(0, rows[0].CtLossBonus);
        Assert.Equal(3400, rows[11].CtLossBonus); // R12 after many CT losses
        Assert.True(rows[12].IsPistol);
        Assert.Equal(0, rows[12].CtLossBonus);
        Assert.Equal(0, rows[12].TLossBonus);
    }

    private static TeamEconomySnapshot Snap(int round, params TeamEconomyPlayer[][] sides) =>
        new(round, sides.SelectMany(x => x).ToList());

    private static TeamEconomyPlayer[] Players(string team, int money, int eq, int count) =>
        Enumerable.Range(0, count)
            .Select(i => new TeamEconomyPlayer((ulong)(team[0] * 1000 + i + 1), team, money, eq))
            .ToArray();
}
