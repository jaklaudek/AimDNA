using AimDNA.Ingest;

namespace AimDNA.Starter.Tests;

public sealed class GrenadeRadarTests
{
    [Theory]
    [InlineData("weapon_flashbang", "flash")]
    [InlineData("weapon_smokegrenade", "smoke")]
    [InlineData("weapon_hegrenade", "he")]
    [InlineData("weapon_molotov", "molotov")]
    [InlineData("weapon_incgrenade", "molotov")]
    [InlineData("weapon_decoy", null)]
    public void LayerOf_MapsKnownGrenades(string weapon, string? layer) =>
        Assert.Equal(layer, GrenadeRadar.LayerOf(weapon));

    [Fact]
    public void BuildTrajectories_UsesDestroyPathsAndRoundLookup()
    {
        var events = new[]
        {
            new GrenadeThrowOrPath("throw", 100, "weapon_flashbang", 1UL, "me", null),
            new GrenadeThrowOrPath("destroy", 140, "weapon_flashbang", 1UL, "me", new[]
            {
                new GrenadePathPoint(10, 20, 5, 100),
                new GrenadePathPoint(50, 20, 10, 120),
                new GrenadePathPoint(100, 40, 0, 140)
            }),
            new GrenadeThrowOrPath("destroy", 200, "weapon_hegrenade", 1UL, "me", new[]
            {
                new GrenadePathPoint(100, 100, 10, 180),
                new GrenadePathPoint(200, 200, 20, 200)
            })
        };

        var paths = GrenadeRadar.BuildTrajectories(events, tick => tick <= 150 ? 1 : 2);

        Assert.Equal(2, paths.Count);
        Assert.Equal("flash", paths[0].Layer);
        Assert.Equal(1, paths[0].Round);
        Assert.Equal(3, paths[0].Points.Count);
        Assert.Equal("he", paths[1].Layer);
        Assert.Equal(2, paths[1].Round);
    }

    [Fact]
    public void BuildFlashEfficiency_AttributesBlindToLatestExplode()
    {
        var bangs = new[]
        {
            new GrenadeDetonation("flash_explode", 100, 42UL, 10, 20, 0),
            new GrenadeDetonation("flash_explode", 200, 42UL, 30, 40, 0)
        };
        var effects = new[]
        {
            new FlashEffect(105, 42UL, 7UL, 7, 1.5, IsTeammate: false),
            new FlashEffect(110, 42UL, 8UL, 8, 0.5, IsTeammate: true),
            new FlashEffect(210, 42UL, 9UL, 9, 2.0, IsTeammate: false),
            new FlashEffect(400, 42UL, 9UL, 9, 3.0, IsTeammate: false) // outside window of both
        };

        var report = GrenadeRadar.BuildFlashEfficiency(bangs, effects, 42UL, tick => tick < 150 ? 1 : 2);

        Assert.Equal(2, report.FlashesThrown);
        Assert.Equal(2, report.FlashesWithEnemyBlind);
        Assert.Equal(2, report.EnemyBlindHits);
        Assert.Equal(1, report.TeammateBlindHits);
        Assert.Equal(3.5, report.EnemyBlindSeconds, 3);
        Assert.Equal(0.5, report.TeammateBlindSeconds, 3);
        Assert.True(report.Markers[0].HitEnemy);
        Assert.Equal(1, report.Markers[0].EnemiesFlashed);
        Assert.Equal(1, report.Markers[0].TeammatesFlashed);
        Assert.Equal(2.0, report.Markers[1].EnemyBlindSeconds, 3);
        Assert.Equal(10, report.Markers[0].X);
        Assert.Equal(30, report.Markers[1].X);
    }

    [Fact]
    public void BuildFlashEfficiency_IgnoresSelfFlash()
    {
        var bangs = new[] { new GrenadeDetonation("flash_explode", 50, 1UL, 1, 2, 3) };
        var effects = new[] { new FlashEffect(55, 1UL, 1UL, 1, 4.0) };

        var report = GrenadeRadar.BuildFlashEfficiency(bangs, effects, 1UL, _ => 1);

        Assert.Equal(1, report.FlashesThrown);
        Assert.Equal(0, report.FlashesWithEnemyBlind);
        Assert.Equal(0, report.EnemyBlindHits);
        Assert.False(report.Markers[0].HitEnemy);
    }

    [Fact]
    public void BuildFlashEfficiency_DedupesSameTickExplode()
    {
        var bangs = new[]
        {
            new GrenadeDetonation("flash_explode", 100, 1UL, 5, 6, 0),
            new GrenadeDetonation("flash_explode", 100, 1UL, 5, 6, 0)
        };
        var effects = new[] { new FlashEffect(105, 1UL, 9UL, 9, 1.0) };

        var report = GrenadeRadar.BuildFlashEfficiency(bangs, effects, 1UL, _ => 3);

        Assert.Equal(1, report.FlashesThrown);
        Assert.Single(report.Markers);
        Assert.Equal(1.0, report.EnemyBlindSeconds, 3);
    }
}
