using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using AimDNA.Ingest;

namespace AimDNA.Starter.Tests;

/// <summary>
/// End to end on a real (truncated) demo: .dem → Go parser → slim document → SQLite → web report API and match list.
/// The demo is the first 10 MB of a de_dust2 competitive match: warmup end, round 1 won by CT, start of round 2.
/// </summary>
public sealed class IngestToReportE2ETests
{
    private const string DemoFile = "e2e_short_de_dust2.dem";
    private const long MatchId = 3852691273462841575L;

    // airan, CT, one P250 headshot kill in round 1.
    private const ulong Subject = 76561198452505093UL;

    private static string DemoPath()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "examples", DemoFile);
        Assert.True(File.Exists(path), $"Brak przykładowego dema {path} (examples/{DemoFile} kopiowany do wyjścia testów).");
        var parser = Path.Combine(AppContext.BaseDirectory, "go-parser", "mysz-demo-parser.exe");
        Assert.True(File.Exists(parser), "Brak go-parser/mysz-demo-parser.exe — zbuduj parser: go build -o mysz-demo-parser.exe .");
        return path;
    }

    [Fact]
    public async Task ShortDemoGoesFromIngestToTheWebReport()
    {
        using var web = new WebFixture();
        var dir = Path.GetDirectoryName(web.BridgeInfoPath)!;
        var store = new MatchStore(IngestDb.OpenReadWrite(Path.Combine(dir, "matches.db")));
        var demo = Path.Combine(dir, "replays", DemoFile);
        Directory.CreateDirectory(Path.GetDirectoryName(demo)!);
        File.Copy(DemoPath(), demo);
        var steps = new List<string>();

        // 1. Ingest: real Go parser, no input logs → demo-only analysis stored in SQLite.
        var result = await new IngestPipeline(store, steps.Add).RunAsync(new PipelineRequest
        {
            DemoPath = demo,
            WorkDirectory = Path.Combine(dir, "work"),
            LogsDirectory = Path.Combine(dir, "logs"),
            LocalSteamId = Subject,
            MatchId = MatchId,
            MatchEndUtc = new DateTimeOffset(2026, 11, 7, 13, 50, 0, TimeSpan.Zero),
            Source = "test"
        });

        Assert.Equal(new[] { "parse", "slim", "pair", "store" }, steps);
        Assert.Equal(MatchId, result.MatchId);
        Assert.Equal(SyncStatuses.NoLogs, result.SyncStatus);
        Assert.True(File.Exists(result.ParsedJsonPath));
        Assert.Equal(10, result.Counts.Players);
        Assert.True(result.Counts.Rounds >= 1, $"rounds={result.Counts.Rounds}");
        Assert.True(result.Counts.Events >= 6, $"events={result.Counts.Events}");

        var row = store.GetMatch(MatchId)!;
        Assert.Equal("de_dust2", row.MapName);
        Assert.Equal("airan", row.LocalPlayerName);
        Assert.Equal((1, 0), (row.ScoreLocal, row.ScoreEnemy));
        Assert.False(row.HasInputLogs);
        Assert.Null(row.Overall);
        var metrics = store.GetMetrics(MatchId);
        Assert.Contains(("demo.kills", 1d), metrics);
        Assert.Contains(("demo.deaths", 0d), metrics);
        var slim = store.GetDocument(MatchId, "demo_slim")!;
        Assert.DoesNotContain("PlayerStateSamples", slim);

        // 2. Report: the web app reads the same database.
        using var client = web.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://localhost") });
        var id = MatchId.ToString(System.Globalization.CultureInfo.InvariantCulture);

        using (var sessions = await GetJson(client, "/api/features"))
        {
            var session = sessions.RootElement.EnumerateArray().Single(s => s.GetProperty("id").GetString() == id);
            Assert.Equal("de_dust2", session.GetProperty("mapName").GetString());
            Assert.Equal("airan", session.GetProperty("localPlayerName").GetString());
            Assert.False(session.GetProperty("syncPassed").GetBoolean());
        }

        using (var rounds = await GetJson(client, $"/api/features/{id}/rounds"))
        {
            var first = rounds.RootElement.EnumerateArray().First();
            Assert.Equal(1, first.GetProperty("round").GetInt32());
            Assert.Equal(1, first.GetProperty("kills").GetInt32());
            Assert.Equal(0, first.GetProperty("deaths").GetInt32());
        }

        using (var timeline = await GetJson(client, $"/api/features/{id}/rounds/1/timeline"))
        {
            Assert.Equal(JsonValueKind.Object, timeline.RootElement.ValueKind);
        }

        using (var scoreboard = await GetJson(client, $"/api/features/{id}/scoreboard"))
        {
            var players = scoreboard.RootElement.GetProperty("teams").EnumerateArray()
                .SelectMany(t => t.GetProperty("rows").EnumerateArray())
                .ToList();
            Assert.Equal(10, players.Count);
            Assert.Contains(scoreboard.RootElement.GetProperty("teams").EnumerateArray(),
                t => t.GetProperty("isLocal").GetBoolean() && t.GetProperty("score").GetInt32() == 1);
        }

        using (var heatmap = await GetJson(client, $"/api/features/{id}/heatmap"))
        {
            Assert.Equal("de_dust2", heatmap.RootElement.GetProperty("mapName").GetString());
        }

        // 3. Match list links the new match to its report page.
        var list = WebUtility.HtmlDecode(await client.GetStringAsync("/matches"));
        Assert.Contains($"href=\"/blazor?match={id}\"", list);
        Assert.Contains("Dust II", list); // display name from wwwroot/maps/maps.json
        Assert.Contains("1:0", list);

        var report = WebUtility.HtmlDecode(await client.GetStringAsync($"/blazor?match={id}"));
        Assert.Contains("airan", report);
        // Dashboard jest podzielony na zakładki (panel-ux.js ukrywa nieaktywne grupy CSS-em), ale serwer
        // renderuje wszystkie — treść meczu (np. scoreboard) musi być w HTML niezależnie od zakładki.
        Assert.Contains("class=\"dash-nav\"", report);
        Assert.Contains("data-tab=\"przeglad\"", report);
        Assert.Contains("data-tab=\"mecz\"", report);
        SqliteConnection.ClearAllPools();
    }

    private static async Task<JsonDocument> GetJson(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url} → {(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body);
    }
}
