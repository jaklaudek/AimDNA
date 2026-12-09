using AimDNA.Ingest;

namespace AimDNA.Starter.Tests;

public sealed class GameModeAndWingmanCropTests
{
    [Theory]
    [InlineData(0, 2, "wingman")]
    [InlineData(0, 1, "competitive")]
    [InlineData(0, 0, "casual")]
    [InlineData(1, 2, "deathmatch")]
    [InlineData(3, 0, "other")]
    public void FromValve_MapsKnownPairs(int gameType, int gameMode, string expected) =>
        Assert.Equal(expected, GameModeLabels.FromValve(gameType, gameMode));

    [Fact]
    public void FromValve_FallsBackToPlayerCountWhenConvarsMissing()
    {
        Assert.Equal(GameModeLabels.Wingman, GameModeLabels.FromValve(null, null, 4));
        Assert.Equal(GameModeLabels.Competitive, GameModeLabels.FromValve(null, null, 10));
        Assert.Equal(GameModeLabels.Other, GameModeLabels.FromValve(null, null, null));
    }

    [Fact]
    public void DisplayName_AndIsWingman()
    {
        Assert.Equal("Wingman", GameModeLabels.DisplayName("wingman"));
        Assert.Equal("Competitive", GameModeLabels.DisplayName("competitive"));
        Assert.True(GameModeLabels.IsWingman("Wingman"));
        Assert.False(GameModeLabels.IsWingman("competitive"));
    }

    [Fact]
    public void MatchAnalyzer_ReadsGameModeLabelIntoMode()
    {
        const string slim = """
            {"MapName":"de_inferno","GameType":0,"GameMode":2,"GameModeLabel":"wingman","Players":[],"CombatEvents":[]}
            """;
        var analysis = MatchAnalyzer.Analyze(slim, null);
        Assert.Equal("wingman", analysis.Mode);
        Assert.Equal("de_inferno", analysis.MapName);
    }

    [Fact]
    public void MatchAnalyzer_OverridesFalseWingmanWhenRosterIs5v5()
    {
        // Parser stamped wingman (end-of-demo Playing() ≤4) but slim roster is 10 T/CT.
        const string slim = """
            {"MapName":"de_dust2","GameModeLabel":"wingman","Players":[
              {"Name":"a","SteamId":1,"Team":"Terrorist","IsBot":false},
              {"Name":"b","SteamId":2,"Team":"Terrorist","IsBot":false},
              {"Name":"c","SteamId":3,"Team":"Terrorist","IsBot":false},
              {"Name":"d","SteamId":4,"Team":"Terrorist","IsBot":false},
              {"Name":"e","SteamId":5,"Team":"Terrorist","IsBot":false},
              {"Name":"f","SteamId":6,"Team":"CounterTerrorist","IsBot":false},
              {"Name":"g","SteamId":7,"Team":"CounterTerrorist","IsBot":false},
              {"Name":"h","SteamId":8,"Team":"CounterTerrorist","IsBot":false},
              {"Name":"i","SteamId":9,"Team":"CounterTerrorist","IsBot":false},
              {"Name":"j","SteamId":10,"Team":"CounterTerrorist","IsBot":false},
              {"Name":"GOTV","SteamId":11,"Team":"Spectator","IsBot":false}
            ],"CombatEvents":[]}
            """;
        Assert.Equal(GameModeLabels.Competitive, MatchAnalyzer.Analyze(slim, null).Mode);
    }

    [Fact]
    public void MatchAnalyzer_LeavesModeNullWhenAbsent()
    {
        const string slim = """{"MapName":"de_dust2","Players":[],"CombatEvents":[]}""";
        Assert.Null(MatchAnalyzer.Analyze(slim, null).Mode);
    }

    [Fact]
    public void WingmanRadarCrop_WorldToStage_FillsCropViewport()
    {
        // Inferno overview: posX=-2087, posY=3870, scale=4.9 — A-site world ≈ crop centre.
        var crop = new WingmanCropRect(480, 360, 520, 560);
        var worldX = -2087 + (480 + 260) * 4.9;
        var worldY = 3870 - (360 + 280) * 4.9;
        var (sx, sy) = WingmanRadarCrop.WorldToStage(worldX, worldY, -2087, 3870, 4.9, crop);
        Assert.InRange(sx, 510, 514);
        Assert.InRange(sy, 510, 514);
    }

    [Fact]
    public void WingmanRadarCrop_WithoutCrop_UsesFullRadarPixels()
    {
        var (sx, sy) = WingmanRadarCrop.WorldToStage(100, 200, 0, 1000, 2, null);
        Assert.Equal(50, sx);
        Assert.Equal(400, sy);
    }

    [Fact]
    public void SaveMatch_PersistsMode()
    {
        using var fixture = new IngestFixture();
        var write = SampleCodes.Match(99, map: "de_inferno");
        write.Mode = GameModeLabels.Wingman;
        fixture.Store.SaveMatch(write);
        var row = fixture.Store.GetMatch(99);
        Assert.NotNull(row);
        Assert.Equal(GameModeLabels.Wingman, row!.Mode);
    }
}
