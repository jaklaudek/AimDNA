using System.Text.Json;
using AimDNA.Starter.Web;
using Xunit;

namespace AimDNA.Starter.Tests;

/// <summary>Detale wizualne CS2: powód końca rundy, multi-kille, CS Rating, rzadkość, gablotka, kursor.</summary>
public sealed class Cs2VisualsTests
{
    private static readonly Dictionary<int, string> Teams = new()
    {
        [1] = "Terrorist", [2] = "Terrorist", [3] = "CounterTerrorist", [4] = "CounterTerrorist",
    };

    [Theory]
    [InlineData(1, "bomb")]
    [InlineData(7, "defuse")]
    [InlineData(8, "elimination")]
    [InlineData(9, "elimination")]
    [InlineData(12, "time")]
    public void RoundEndReason_FromDemoReasonCode(int reason, string expected)
    {
        var end = new ParsedRoundEndJson { RoundIndex = 1, Tick = 100, Winner = "Terrorist", Reason = reason };
        Assert.Equal(expected, MatchEventsService.RoundEndReason(end, new ParsedDemoMinimalJson(), Teams, _ => true));
    }

    [Fact]
    public void RoundEndReason_OldJson_InfersFromBombAndDeaths()
    {
        var demo = new ParsedDemoMinimalJson
        {
            ObjectiveEvents = new() { new ParsedObjectiveJson { EventType = "bomb_exploded", Tick = 50 } },
            CombatEvents = new() { new ParsedCombatJson { EventType = "player_death", Tick = 40, VictimUserId = 1 } },
        };
        var tWin = new ParsedRoundEndJson { Winner = "Terrorist", Tick = 100 };
        Assert.Equal("bomb", MatchEventsService.RoundEndReason(tWin, demo, Teams, _ => true));

        // CT wygrywa bez podłożenia, a zginął tylko jeden z dwóch T → koniec czasu.
        var noBomb = new ParsedDemoMinimalJson { CombatEvents = demo.CombatEvents };
        var ctWin = new ParsedRoundEndJson { Winner = "CounterTerrorist", Tick = 100 };
        Assert.Equal("time", MatchEventsService.RoundEndReason(ctWin, noBomb, Teams, _ => true));

        noBomb.CombatEvents!.Add(new ParsedCombatJson { EventType = "player_death", Tick = 60, VictimUserId = 2 });
        Assert.Equal("elimination", MatchEventsService.RoundEndReason(ctWin, noBomb, Teams, _ => true));
    }

    [Theory]
    [InlineData(2, null)]
    [InlineData(3, "3K")]
    [InlineData(4, "4K")]
    [InlineData(5, "ACE")]
    public void MultiKill_Labels(int kills, string? expected) =>
        Assert.Equal(expected, CsVisuals.MultiKill(kills)?.Label);

    [Theory]
    [InlineData(4999, "gray")]
    [InlineData(5000, "lightblue")]
    [InlineData(12500, "blue")]
    [InlineData(18342, "purple")]
    [InlineData(22000, "pink")]
    [InlineData(29999, "red")]
    [InlineData(30000, "gold")]
    public void RatingTier_MatchesPremierBands(int rating, string tier) =>
        Assert.Equal(tier, CsVisuals.RatingTier(rating).Tier);

    [Fact]
    public void SplitRating_SeparatesThousands()
    {
        Assert.Equal(("18", ",342"), CsVisuals.SplitRating(18342));
        Assert.Equal(("7", ",005"), CsVisuals.SplitRating(7005));
        Assert.Equal(("950", ""), CsVisuals.SplitRating(950));
    }

    [Theory]
    [InlineData(10, "consumer")]
    [InlineData(45, "industrial")]
    [InlineData(55, "milspec")]
    [InlineData(65, "restricted")]
    [InlineData(75, "classified")]
    [InlineData(85, "covert")]
    [InlineData(90, "gold")]
    public void Rarity_FollowsWeeklyThresholds(double score, string slug) =>
        Assert.Equal(slug, CsVisuals.Rarity(score).Slug);

    [Fact]
    public void PlayerRank_PremierDetection()
    {
        Assert.True(new PlayerRankDto(18342, 11, 10).IsPremier);
        Assert.False(new PlayerRankDto(15, 12, 10).IsPremier);
        Assert.Equal("Legendary Eagle", CsVisuals.CompetitiveRankName(15));
    }

    [Fact]
    public void CrosshairCursor_IsDataUriWithCenteredHotspot()
    {
        var c = new CrosshairViewDto(4, 2, 1, -2, 0, 255, 0, 255, true, false, false, 1, "");
        var css = CsVisuals.CrosshairCursor(c);
        Assert.StartsWith("url(\"data:image/svg+xml,", css);
        Assert.EndsWith(" 24 24, crosshair", css);
        Assert.Equal("crosshair", CsVisuals.CrosshairCursor(null));
    }

    [Fact]
    public void Showcase_KeepsOnlyCollectibles_CoinsFirst()
    {
        const string json = """
        {"descriptions":[
          {"market_name":"AK-47 | Redline","icon_url":"a","tags":[{"category":"Type","internal_name":"CSGO_Type_Rifle"}]},
          {"market_name":"Copenhagen 2024 Pin","icon_url":"p","tags":[{"category":"Type","internal_name":"CSGO_Type_Collectible"},{"category":"Rarity","color":"4b69ff"}]},
          {"market_name":"2024 Service Medal","icon_url":"m","tags":[{"category":"Type","internal_name":"CSGO_Type_Collectible"}]},
          {"market_name":"Diamond Shanghai 2024 Viewer Pass Coin","icon_url":"c","tags":[{"category":"Type","internal_name":"CSGO_Type_Collectible"}]}
        ]}
        """;
        using var doc = JsonDocument.Parse(json);
        var items = SteamInventoryService.ParseShowcase(doc.RootElement);
        Assert.Equal(new[] { "coin", "medal", "pin" }, items.Select(i => i.Kind));
        Assert.Equal("#4b69ff", items[2].RarityColor);
        Assert.Contains("/economy/image/c/", items[0].IconUrl);
    }
}
