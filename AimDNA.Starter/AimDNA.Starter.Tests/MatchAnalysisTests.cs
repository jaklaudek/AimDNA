using System.Text.Json;
using AimDNA.Ingest;

namespace AimDNA.Starter.Tests;

public sealed class MatchAnalyzerTests
{
    private const ulong Me = 76561198294090615UL;
    private const ulong Foe = 76561198000000002UL;

    private static string Slim(string round2Winner = "Terrorist") => $$"""
        {
          "MapName": "de_dust2",
          "PlaybackTimeSeconds": 1800,
          "RoundStartTicks": [100, 1000],
          "Players": [
            {"Name": "me", "SteamId": {{Me}}, "Team": "CounterTerrorist"},
            {"Name": "foe", "SteamId": {{Foe}}, "Team": "Terrorist"},
            {"Name": "bot", "SteamId": 0, "IsBot": true}
          ],
          "BehavioralProfiles": [{"PlayerName": "me", "Kills": 2, "Deaths": 1, "Adr": 80.5, "HeadshotPercent": 50}],
          "CombatEvents": [
            {"EventType": "player_death", "Tick": 400, "AttackerSteamId": {{Me}}, "VictimSteamId": {{Foe}}, "Weapon": "ak47", "IsHeadshot": true},
            {"EventType": "player_death", "Tick": 1200, "AttackerSteamId": {{Foe}}, "VictimSteamId": {{Me}}, "AssisterSteamId": {{Me}}, "Weapon": "awp", "IsHeadshot": false},
            {"EventType": "player_hurt", "Tick": 410}
          ],
          "ObjectiveEvents": [
            {"EventType": "bomb_planted", "Tick": 500, "PlayerSteamId": {{Foe}}, "Site": "A"},
            {"EventType": "bomb_begindefuse", "Tick": 600}
          ],
          "EconomySnapshots": [
            {"Tick": 100, "RoundIndex": 1, "PlayerEconomy": [{"SteamId": {{Me}}, "Team": "CounterTerrorist"}]},
            {"Tick": 1000, "RoundIndex": 2, "PlayerEconomy": [{"SteamId": {{Me}}, "Team": "CounterTerrorist"}]}
          ],
          "RoundEndEvents": [
            {"Tick": 900, "RoundIndex": 1, "Winner": "CounterTerrorist"},
            {"Tick": 1900, "RoundIndex": 2, "Winner": "{{round2Winner}}"}
          ]
        }
        """;

    [Fact]
    public void ExtractsScoreboardWithoutBotsAndFlagsTheLocalPlayer()
    {
        var analysis = MatchAnalyzer.Analyze(Slim(), Me);

        Assert.Equal("de_dust2", analysis.MapName);
        Assert.Equal(2, analysis.Players.Count);
        var me = analysis.Players.Single(p => p.IsLocal);
        Assert.Equal("me", me.Name);
        Assert.Equal(2, me.Kills);
        Assert.Equal(80.5, me.Adr);
        Assert.Equal(1, me.Assists);
        Assert.Equal("me", analysis.LocalName);
        Assert.Equal("CounterTerrorist", analysis.LocalSideStart);
    }

    [Fact]
    public void ScoreAndResultFollowTheLocalPlayersSide()
    {
        var draw = MatchAnalyzer.Analyze(Slim(), Me);
        var win = MatchAnalyzer.Analyze(Slim("CounterTerrorist"), Me);
        var loss = MatchAnalyzer.Analyze(Slim().Replace("\"Winner\": \"CounterTerrorist\"", "\"Winner\": \"Terrorist\""), Me);

        Assert.Equal((1, 1, "draw"), (draw.ScoreLocal, draw.ScoreEnemy, draw.Result));
        Assert.Equal((2, 0, "win"), (win.ScoreLocal, win.ScoreEnemy, win.Result));
        Assert.Equal((0, 2, "loss"), (loss.ScoreLocal, loss.ScoreEnemy, loss.Result));
    }

    [Fact]
    public void RoundsGetTicksAndEventsAreAssignedToTheirRound()
    {
        var analysis = MatchAnalyzer.Analyze(Slim(), Me);

        Assert.Equal(new[] { 1, 2 }, analysis.Rounds.Select(r => r.RoundNo).ToArray());
        Assert.Equal(new int?[] { 100, 1000 }, analysis.Rounds.Select(r => r.StartTick).ToArray());
        Assert.Equal(new int?[] { 900, 1900 }, analysis.Rounds.Select(r => r.EndTick).ToArray());

        var kills = analysis.Events.Where(e => e.Kind == "kill").ToList();
        Assert.Equal(2, kills.Count);
        Assert.Equal(1, kills[0].RoundNo);
        Assert.True(kills[0].Headshot);
        Assert.Equal(2, kills[1].RoundNo);
        var plant = analysis.Events.Single(e => e.Kind == "bomb_planted");
        Assert.Equal(1, plant.RoundNo);
        Assert.Contains("\"site\":\"A\"", plant.PayloadJson);
        Assert.DoesNotContain(analysis.Events, e => e.Kind == "bomb_begindefuse");
    }

    [Fact]
    public void UnknownLocalPlayerYieldsNoScoreButStillListsPlayers()
    {
        var analysis = MatchAnalyzer.Analyze(Slim(), null);

        Assert.Null(analysis.ScoreLocal);
        Assert.Null(analysis.Result);
        Assert.Equal(2, analysis.Players.Count);
        Assert.DoesNotContain(analysis.Players, p => p.IsLocal);
    }

    [Fact]
    public void EmptyDocumentDoesNotThrow()
    {
        var analysis = MatchAnalyzer.Analyze("{}", Me);

        Assert.Equal("unknown", analysis.MapName);
        Assert.Empty(analysis.Players);
        Assert.Empty(analysis.Rounds);
    }

    [Fact]
    public void SlimExtractionKeepsOnlyTheDashboardBlocks()
    {
        const string parsed = """
            {"MapName":"de_dust2","TickRate":64,"PlaybackTimeSeconds":10.5,
             "PlayerStateSamples":[{"Tick":1,"X":1},{"Tick":2,"X":2}],
             "CombatEvents":[{"EventType":"player_death","Tick":3}]}
            """;

        var slim = SlimDemo.Extract(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(parsed)));

        using var doc = JsonDocument.Parse(slim);
        Assert.Equal("de_dust2", doc.RootElement.GetProperty("MapName").GetString());
        Assert.True(doc.RootElement.TryGetProperty("CombatEvents", out _));
        Assert.False(doc.RootElement.TryGetProperty("PlayerStateSamples", out _));
    }

    [Fact]
    public void SlimExtractionRejectsEmptyInput()
    {
        Assert.ThrowsAny<Exception>(() => SlimDemo.Extract(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("null"))));
    }
}

public sealed class AnonymizerTests
{
    private const ulong Me = 76561198294090615UL;

    private static Anonymizer Create() => new(Me, new (ulong, string?)[]
    {
        (Me, "me"),
        (76561198000000009UL, "Zed"),
        (76561198000000002UL, "Abe"),
        (76561198000000005UL, "x")
    });

    [Fact]
    public void OtherPlayersGetStableAliasesOrderedBySteamId()
    {
        var anonymizer = Create();

        Assert.Equal(3, anonymizer.AliasCount);
        Assert.Equal("76561199000000001", anonymizer.AliasSteamId("76561198000000002"));
        Assert.Equal("76561199000000002", anonymizer.AliasSteamId("76561198000000005"));
        Assert.Equal("76561199000000003", anonymizer.AliasSteamId("76561198000000009"));
        Assert.Null(anonymizer.AliasSteamId(Me.ToString()));
        Assert.Null(anonymizer.AliasSteamId("nonsense"));
    }

    [Fact]
    public void ReplacesNamesAndSteamIdsEverywhereExceptForTheLocalPlayer()
    {
        var json = $$"""
            {"Players":[{"Name":"me","SteamId":{{Me}}},{"Name":"Abe","SteamId":76561198000000002},{"Name":"Zed","SteamId":76561198000000009}],
             "Kills":[{"Attacker":"Abe","Victim":"me","VictimSteamId":{{Me}},"AttackerSteamId":76561198000000002}],
             "Names":["Zed","me","untouched"]}
            """;

        var result = Create().Apply(json);

        Assert.DoesNotContain("Abe", result);
        Assert.DoesNotContain("Zed", result);
        Assert.DoesNotContain("76561198000000002", result);
        Assert.DoesNotContain("76561198000000009", result);
        Assert.Contains("\"me\"", result);
        Assert.Contains(Me.ToString(), result);
        Assert.Contains("Gracz 1", result);
        Assert.Contains("untouched", result);
        Assert.Contains("76561199000000001", result);
    }

    [Fact]
    public void ShortNamesAreNotAliasedToAvoidMangledText()
    {
        var result = Create().Apply("{\"text\":\"x marks the spot\",\"short\":\"x\"}");

        Assert.Contains("\"short\":\"x\"", result);
        Assert.Contains("x marks the spot", result);
    }

    [Fact]
    public void DoesNotRewriteSubstringsOfLargerStrings()
    {
        var result = Create().Apply("{\"chat\":\"Abe is good\"}");

        Assert.Contains("Abe is good", result);
    }

    [Fact]
    public void ResultIsStillValidJson()
    {
        var result = Create().Apply("{\"a\":[1,2,{\"b\":null}],\"c\":76561198000000002}");

        using var doc = JsonDocument.Parse(result);
        Assert.Equal(76561199000000001UL, doc.RootElement.GetProperty("c").GetUInt64());
    }
}

public sealed class LogPairingTests
{
    private static readonly DateTimeOffset End = new(2026, 11, 3, 20, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Duration = TimeSpan.FromMinutes(40);

    private static LogCandidate Log(string name, DateTimeOffset start, DateTimeOffset end) =>
        new(name + ".mll.gz", null, Guid.NewGuid(), start, end);

    [Fact]
    public void ChoosesTheSessionThatCoversTheMatch()
    {
        var good = Log("good", End.AddMinutes(-45), End.AddMinutes(5));
        var other = Log("other", End.AddHours(-9), End.AddHours(-8));

        var result = LogPairing.PickBest(new[] { other, good }, End, Duration);

        Assert.Same(good, result.Chosen);
        Assert.Null(result.Reason);
    }

    [Fact]
    public void PrefersTheLargerOverlapWhenSeveralSessionsTouchTheMatch()
    {
        var partial = Log("partial", End.AddMinutes(-60), End.AddMinutes(-10));
        var full = Log("full", End.AddMinutes(-50), End.AddMinutes(10));

        Assert.Same(full, LogPairing.PickBest(new[] { partial, full }, End, Duration).Chosen);
    }

    [Fact]
    public void ToleratesClockSkewWithinTheSlack()
    {
        var late = Log("late", End.AddMinutes(8), End.AddMinutes(80));
        var shifted = Log("shifted", End.AddMinutes(-48), End.AddMinutes(-9));

        Assert.Same(shifted, LogPairing.PickBest(new[] { late, shifted }, End, Duration).Chosen);
    }

    [Fact]
    public void RejectsSessionsThatCoverTooLittleOfTheMatch()
    {
        var brief = Log("brief", End.AddMinutes(-39), End.AddMinutes(-30));

        var result = LogPairing.PickBest(new[] { brief }, End, Duration);

        Assert.Null(result.Chosen);
        Assert.NotNull(result.Reason);
    }

    [Fact]
    public void NoCandidatesGivesAReason()
    {
        var result = LogPairing.PickBest(Array.Empty<LogCandidate>(), End, Duration);

        Assert.Null(result.Chosen);
        Assert.Contains("Brak", result.Reason);
    }

    [Fact]
    public void FarAwaySessionsNeverMatch()
    {
        var yesterday = Log("yesterday", End.AddDays(-1).AddMinutes(-60), End.AddDays(-1));

        Assert.Null(LogPairing.PickBest(new[] { yesterday }, End, Duration).Chosen);
    }
}

public sealed class FeaturesSummaryTests
{
    private const string Full = """
        {"SchemaVersion":"v4","ConfigSchemaVersion":"c2","MapName":"de_dust2","LocalPlayerName":"me",
         "LocalPlayerSteamId":76561198294090615,"SyncPassed":true,"SyncReport":{"FailureReason":null},
         "Profile":{"Overall":65.5,"TiltMeter":20,"Archetype":"Trader",
           "Dimensions":{"Psychomotor":60,"Tactical":70,"Combat":55,"StressTilt":80,"Strategic":50}},
         "Combat":{"Overall":{"Accuracy":0.21,"HeadshotHitShare":0.4},"CounterStrafe":{"CounterStrafeRate":0.3},
                   "CrosshairPlacement":{"MedianAngleDeg":7.5}},
         "ReactionTime":{"MedianAcceptedReactionTimeMs":280},
         "Jitter":{"StressToCalmRmsRatio":null}}
        """;

    [Fact]
    public void ReadsHeadlineFieldsAndMetrics()
    {
        var summary = FeaturesSummary.Parse(Full);

        Assert.Equal("v4", summary.SchemaVersion);
        Assert.Equal("c2", summary.ConfigSchemaVersion);
        Assert.True(summary.SyncPassed);
        Assert.Equal(76561198294090615UL, summary.LocalSteamId);
        Assert.Equal("me", summary.LocalName);
        Assert.Equal(65.5, summary.Overall);
        Assert.Equal("Trader", summary.Archetype);
        Assert.Equal(65.5, summary.Metrics["profile.overall"]);
        Assert.Equal(20, summary.Metrics["profile.tilt"]);
        Assert.Equal(60, summary.Metrics["dim.psychomotor"]);
        Assert.Equal(0.21, summary.Metrics["combat.accuracy"]);
        Assert.Equal(7.5, summary.Metrics["combat.crosshair_median_deg"]);
        Assert.Equal(280, summary.Metrics["rt.median_ms"]);
        Assert.NotNull(summary.ProfileJson);
    }

    [Fact]
    public void NullMetricsAreSkippedInsteadOfBecomingZero()
    {
        var summary = FeaturesSummary.Parse(Full);

        Assert.DoesNotContain("jitter.stress_to_calm", summary.Metrics.Keys);
    }

    [Fact]
    public void SummaryJsonListsMetricsSortedAndRounded()
    {
        var json = FeaturesSummary.Parse(Full).ToSummaryJson();

        using var doc = JsonDocument.Parse(json);
        Assert.Equal("v4", doc.RootElement.GetProperty("schemaVersion").GetString());
        var names = doc.RootElement.GetProperty("metrics").EnumerateObject().Select(p => p.Name).ToList();
        Assert.Equal(names.OrderBy(n => n, StringComparer.Ordinal).ToList(), names);
    }

    [Fact]
    public void DemoOnlyDocumentIsRecognisedAndCarriesNoProfile()
    {
        var json = FeaturesSummary.BuildDemoOnlyDocument("de_dust2", "me", 76561198294090615UL, "no_input_logs");

        var summary = FeaturesSummary.Parse(json);

        Assert.Equal(FeaturesSummary.DemoOnlySchema, summary.SchemaVersion);
        Assert.False(summary.SyncPassed);
        Assert.Null(summary.Overall);
        Assert.Equal("de_dust2", summary.MapName);
        Assert.Equal(76561198294090615UL, summary.LocalSteamId);
        Assert.Empty(summary.Metrics);
        Assert.Contains("no_input_logs", json);
    }

    [Fact]
    public void FailureReasonFromTheSyncReportIsExposed()
    {
        var summary = FeaturesSummary.Parse("{\"SyncPassed\":false,\"SyncReport\":{\"FailureReason\":\"drift\"}}");

        Assert.False(summary.SyncPassed);
        Assert.Equal("drift", summary.SyncFailureReason);
    }

    [Fact]
    public void InvalidJsonThrows()
    {
        Assert.ThrowsAny<JsonException>(() => FeaturesSummary.Parse("not json"));
    }
}
