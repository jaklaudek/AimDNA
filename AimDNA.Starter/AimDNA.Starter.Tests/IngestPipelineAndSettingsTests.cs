using System.Text;
using System.Text.Json;
using AimDNA.Ingest;

namespace AimDNA.Starter.Tests;

public sealed class SecretStoreTests
{
    [Fact]
    public void ValuesRoundTripAndNeverAppearInThePlainFile()
    {
        using var fixture = new IngestFixture();
        var path = Path.Combine(fixture.Dir, "secrets.bin");
        var store = new SecretStore(path);

        store.Set(SecretKeys.SteamApiKey, "ABCDEF0123456789SECRETKEY");
        store.Set(SecretKeys.AuthCode, "AAAA-BBBBB-CCCC");

        Assert.Equal("ABCDEF0123456789SECRETKEY", new SecretStore(path).Get(SecretKeys.SteamApiKey));
        Assert.Equal("AAAA-BBBBB-CCCC", new SecretStore(path).Get(SecretKeys.AuthCode));
        var raw = File.ReadAllBytes(path);
        Assert.DoesNotContain("SECRETKEY", Encoding.UTF8.GetString(raw));
        Assert.DoesNotContain("SECRETKEY", Encoding.Unicode.GetString(raw));
        Assert.DoesNotContain(SecretKeys.SteamApiKey, Encoding.UTF8.GetString(raw));
    }

    [Fact]
    public void MissingFileAndMissingKeysReturnNull()
    {
        using var fixture = new IngestFixture();
        var store = new SecretStore(Path.Combine(fixture.Dir, "none.bin"));

        Assert.Null(store.Get(SecretKeys.SteamApiKey));
    }

    [Fact]
    public void SettingEmptyValueRemovesTheKeyAndKeepsTheOthers()
    {
        using var fixture = new IngestFixture();
        var store = new SecretStore(Path.Combine(fixture.Dir, "s.bin"));
        store.Set("a", "1");
        store.Set("b", "2");

        store.Set("a", "");

        Assert.Null(store.Get("a"));
        Assert.Equal("2", store.Get("b"));
    }

    [Fact]
    public void ClearDeletesTheFile()
    {
        using var fixture = new IngestFixture();
        var path = Path.Combine(fixture.Dir, "s.bin");
        var store = new SecretStore(path);
        store.Set("a", "1");

        store.Clear();

        Assert.False(File.Exists(path));
        Assert.Null(store.Get("a"));
        store.Clear();
    }

    [Fact]
    public void CorruptFileIsTreatedAsEmptyInsteadOfThrowing()
    {
        using var fixture = new IngestFixture();
        var path = Path.Combine(fixture.Dir, "s.bin");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4, 5 });
        var store = new SecretStore(path);

        Assert.Null(store.Get("a"));
        store.Set("a", "1");
        Assert.Equal("1", store.Get("a"));
    }
}

public sealed class IngestSettingsTests
{
    [Fact]
    public void DefaultsMatchTheAgreedBehaviour()
    {
        var settings = new IngestSettings();

        Assert.Equal(IngestMode.Notify, settings.Mode);
        Assert.False(settings.AnonymizeOthers);
        Assert.False(settings.KeepDemo);
        Assert.True(settings.HeavyStepsOnlyWhenCs2Closed);
        Assert.True(settings.AutoDownloadViaCs2);
    }

    [Fact]
    public void MatchUrlOpensTheDashboardOnThatMatch()
    {
        var settings = new IngestSettings { DashboardUrl = "http://localhost:5013/" };

        Assert.Equal("http://localhost:5013/blazor?match=42", settings.MatchUrl(42));
        Assert.Equal("http://localhost:5013/blazor?match=-7", settings.MatchUrl(-7));
    }

    [Fact]
    public void DashboardLaunchCommandOverrideWinsOverAutoDetect()
    {
        var settings = new IngestSettings
        {
            DashboardUrl = "http://localhost:5013",
            DashboardLaunchCommand = "C:\\tools\\my-dash.exe --port 5013"
        };

        Assert.Equal(settings.DashboardLaunchCommand, IngestCoordinator.ResolveDashboardLaunchCommand(settings));
    }

    [Fact]
    public void DashboardLaunchCommandAutoDetectsSiblingWebProjectWhenUnset()
    {
        var settings = new IngestSettings { DashboardUrl = "http://localhost:5013" };
        var resolved = IngestCoordinator.ResolveDashboardLaunchCommand(settings);
        var webProj = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads", "AimDNA", "AimDNA.Starter.Web", "AimDNA.Starter.Web.csproj");

        if (!File.Exists(webProj))
        {
            return; // machine without the thesis Downloads layout
        }

        Assert.NotNull(resolved);
        Assert.Contains("AimDNA.Starter.Web.csproj", resolved, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("--urls http://localhost:5013", resolved, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExplicitDatabasePathWinsOverTheDefault()
    {
        Assert.Equal(@"D:\x\m.db", new IngestSettings { DatabasePath = @"D:\x\m.db" }.EffectiveDatabasePath());
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(IngestSettings.DatabasePathVariable)))
        {
            Assert.EndsWith("matches.db", new IngestSettings().EffectiveDatabasePath());
        }
    }

    [Fact]
    public void ModeIsStoredAsReadableTextAndNoSecretFieldsExist()
    {
        var json = JsonSerializer.Serialize(new IngestSettings { Mode = IngestMode.Auto });

        Assert.Contains("\"Mode\":\"Auto\"", json);
        Assert.DoesNotContain("ApiKey", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AuthCode", json, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(IngestMode.Auto, JsonSerializer.Deserialize<IngestSettings>(json)!.Mode);
    }

    [Fact]
    public void SettingsFilePreservesIngestAndDisplayWhenTheCallerOmitsThem()
    {
        using var fixture = new IngestFixture();
        var store = new AppSettingsStore(Path.Combine(fixture.Dir, "settings.json"));
        store.Save(new AppSettings
        {
            LogsDirectory = @"D:\logs",
            Ingest = new IngestSettings { Mode = IngestMode.Auto, KeepDemo = true, AnonymizeOthers = true },
            Display = DisplayProfile.Default
        });

        store.Save(new AppSettings { LogsDirectory = @"E:\other", LocalPlayerSteamId = 76561198294090615UL });
        var loaded = store.Load();

        Assert.Equal(@"E:\other", loaded.LogsDirectory);
        Assert.Equal(76561198294090615UL, loaded.LocalPlayerSteamId);
        Assert.Equal(IngestMode.Auto, loaded.Ingest!.Mode);
        Assert.True(loaded.Ingest.KeepDemo);
        Assert.True(loaded.Ingest.AnonymizeOthers);
        Assert.NotNull(loaded.Display);
    }

    [Fact]
    public void OldSettingsFileWithoutIngestLoadsWithDefaults()
    {
        using var fixture = new IngestFixture();
        var path = fixture.File("settings.json", "{\"LogsDirectory\":\"D:\\\\logs\",\"LocalPlayerSteamId\":1}");

        var loaded = new AppSettingsStore(path).Load();

        Assert.Null(loaded.Ingest);
        Assert.Equal(IngestMode.Notify, loaded.EffectiveIngest.Mode);
    }
}

public sealed class MatchEndDetectionTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 3, 20, 0, 0, TimeSpan.Zero);

    [Fact]
    public void GameoverTransitionFiresOnce()
    {
        Assert.True(Cs2GameStateListener.IsMatchEndTransition("live", "gameover", DateTimeOffset.MinValue, Now));
        Assert.True(Cs2GameStateListener.IsMatchEndTransition(null, "gameover", DateTimeOffset.MinValue, Now));
        Assert.False(Cs2GameStateListener.IsMatchEndTransition("gameover", "gameover", DateTimeOffset.MinValue, Now));
    }

    [Theory]
    [InlineData("warmup")]
    [InlineData("live")]
    [InlineData("intermission")]
    [InlineData(null)]
    public void OtherPhasesNeverFire(string? phase)
    {
        Assert.False(Cs2GameStateListener.IsMatchEndTransition("live", phase, DateTimeOffset.MinValue, Now));
    }

    [Fact]
    public void RepeatedTransitionsWithinTwoMinutesAreDebounced()
    {
        Assert.False(Cs2GameStateListener.IsMatchEndTransition("live", "gameover", Now.AddSeconds(-90), Now));
        Assert.True(Cs2GameStateListener.IsMatchEndTransition("live", "gameover", Now.AddSeconds(-130), Now));
    }

    [Fact]
    public void PhaseIsReadFromTheMapBlock()
    {
        Assert.Equal("gameover", Cs2GameStateListener.ParsePhase("{\"map\":{\"phase\":\"gameover\",\"name\":\"de_dust2\"}}"));
        Assert.Null(Cs2GameStateListener.ParsePhase("{\"map\":{}}"));
        Assert.Null(Cs2GameStateListener.ParsePhase("{\"player\":{}}"));
        Assert.Null(Cs2GameStateListener.ParsePhase("{\"map\":{\"phase\":5}}"));
        Assert.Null(Cs2GameStateListener.ParsePhase("garbage"));
    }
}

public sealed class IngestPipelineTests
{
    private const ulong Me = 76561198294090615UL;
    private const ulong Foe = 76561198000000002UL;

    private static string WriteParsed(IngestFixture fixture, string name = "parsed.json") => fixture.File(name, $$"""
        {
          "MapName": "de_mirage", "TickRate": 64, "PlaybackTimeSeconds": 1500,
          "RoundStartTicks": [100],
          "Players": [{"Name": "me", "SteamId": {{Me}}, "Team": "CounterTerrorist"}, {"Name": "FoeName", "SteamId": {{Foe}}, "Team": "Terrorist"}],
          "BehavioralProfiles": [{"PlayerName": "me", "Kills": 1, "Deaths": 0, "Adr": 70, "HeadshotPercent": 100}],
          "CombatEvents": [{"EventType": "player_death", "Tick": 300, "AttackerSteamId": {{Me}}, "VictimSteamId": {{Foe}}, "Weapon": "ak47", "IsHeadshot": true}],
          "EconomySnapshots": [{"Tick": 100, "RoundIndex": 1, "PlayerEconomy": [{"SteamId": {{Me}}, "Team": "CounterTerrorist"}]}],
          "RoundEndEvents": [{"Tick": 900, "RoundIndex": 1, "Winner": "CounterTerrorist"}],
          "PlayerStateSamples": [{"Tick": 1, "X": 1.0}]
        }
        """);

    private static PipelineRequest Request(IngestFixture fixture, string parsed, bool anonymize = false, string? features = null) => new()
    {
        ParsedJsonPath = parsed,
        WorkDirectory = fixture.NewDirectory("work"),
        LogsDirectory = fixture.NewDirectory("logs"),
        LocalSteamId = Me,
        MatchId = 3851295651757294089L,
        MatchEndUtc = new DateTimeOffset(2026, 11, 1, 20, 0, 0, TimeSpan.Zero),
        ShareCodeText = SampleCodes.Premier,
        AnonymizeOthers = anonymize,
        ExistingFeaturesPath = features,
        Source = "test"
    };

    [Fact]
    public async Task MatchWithoutInputLogsIsStoredAsDemoOnly()
    {
        using var fixture = new IngestFixture();
        var steps = new List<string>();

        var result = await new IngestPipeline(fixture.Store, steps.Add).RunAsync(Request(fixture, WriteParsed(fixture)));

        Assert.Equal(SyncStatuses.NoLogs, result.SyncStatus);
        Assert.Equal(3851295651757294089L, result.MatchId);
        Assert.Equal(new[] { "slim", "pair", "store" }, steps);
        var row = fixture.Store.GetMatch(result.MatchId)!;
        Assert.Equal("de_mirage", row.MapName);
        Assert.Equal((1, 0, "win"), (row.ScoreLocal, row.ScoreEnemy, row.Result));
        Assert.False(row.HasInputLogs);
        Assert.Equal("me", row.LocalPlayerName);
        Assert.Null(row.Overall);
        Assert.Equal(SampleCodes.Premier, row.ShareCode);
        Assert.Equal(2, result.Counts.Players);
        Assert.Equal(1, result.Counts.Rounds);
        Assert.Equal(1, result.Counts.Events);
        Assert.Equal(2, result.Counts.Documents);
        using var features = JsonDocument.Parse(fixture.Store.GetDocument(result.MatchId, "features")!);
        Assert.Equal(FeaturesSummary.DemoOnlySchema, features.RootElement.GetProperty("SchemaVersion").GetString());
    }

    [Fact]
    public async Task StoredSlimDocumentOmitsThePerTickSamples()
    {
        using var fixture = new IngestFixture();

        var result = await new IngestPipeline(fixture.Store).RunAsync(Request(fixture, WriteParsed(fixture)));

        var slim = fixture.Store.GetDocument(result.MatchId, "demo_slim")!;
        Assert.DoesNotContain("PlayerStateSamples", slim);
        Assert.Contains("CombatEvents", slim);
    }

    [Fact]
    public async Task ExistingFeaturesAreReusedWithoutRunningTheFeaturePipeline()
    {
        using var fixture = new IngestFixture();
        var features = fixture.File("features.json", $$"""
            {"SchemaVersion":"v4","MapName":"de_mirage","LocalPlayerName":"me","LocalPlayerSteamId":{{Me}},"SyncPassed":true,
             "Profile":{"Overall":72.5,"TiltMeter":10,"Archetype":"Entry","Dimensions":{"Psychomotor":70,"Tactical":70,"Combat":70,"StressTilt":70,"Strategic":70} }
            }
            """);
        var steps = new List<string>();

        var result = await new IngestPipeline(fixture.Store, steps.Add).RunAsync(Request(fixture, WriteParsed(fixture), features: features));

        Assert.Equal(SyncStatuses.Ok, result.SyncStatus);
        Assert.DoesNotContain("features", steps);
        var row = fixture.Store.GetMatch(result.MatchId)!;
        Assert.Equal(72.5, row.Overall);
        Assert.Equal("Entry", row.Archetype);
        Assert.True(row.HasInputLogs);
        Assert.Contains(("profile.overall", 72.5), fixture.Store.GetMetrics(result.MatchId));
        Assert.Contains(("demo.kills", 1d), fixture.Store.GetMetrics(result.MatchId));
    }

    [Fact]
    public async Task FailedSyncInExistingFeaturesIsReported()
    {
        using var fixture = new IngestFixture();
        var features = fixture.File("features.json", "{\"SchemaVersion\":\"v4\",\"SyncPassed\":false,\"SyncReport\":{\"FailureReason\":\"drift\"}}");

        var result = await new IngestPipeline(fixture.Store).RunAsync(Request(fixture, WriteParsed(fixture), features: features));

        Assert.Equal(SyncStatuses.SyncFailed, result.SyncStatus);
        Assert.Equal("drift", result.SyncDetail);
    }

    [Fact]
    public async Task AnonymisationHidesOtherPlayersButKeepsTheLocalOne()
    {
        using var fixture = new IngestFixture();

        var result = await new IngestPipeline(fixture.Store).RunAsync(Request(fixture, WriteParsed(fixture), anonymize: true));

        var slim = fixture.Store.GetDocument(result.MatchId, "demo_slim")!;
        Assert.DoesNotContain("FoeName", slim);
        Assert.DoesNotContain(Foe.ToString(), slim);
        Assert.Contains("Gracz 1", slim);
        Assert.Contains("\"me\"", slim);
        Assert.True(fixture.Store.GetMatch(result.MatchId)!.Anonymized);
        using var connection = fixture.Db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT group_concat(name || ':' || steam_id) FROM players";
        var players = (string)command.ExecuteScalar()!;
        Assert.DoesNotContain("FoeName", players);
        Assert.DoesNotContain(Foe.ToString(), players);
        Assert.Contains(Me.ToString(), players);
    }

    [Fact]
    public async Task AnonymisationIsOffByDefault()
    {
        using var fixture = new IngestFixture();

        var result = await new IngestPipeline(fixture.Store).RunAsync(Request(fixture, WriteParsed(fixture)));

        Assert.Contains("FoeName", fixture.Store.GetDocument(result.MatchId, "demo_slim")!);
        Assert.False(fixture.Store.GetMatch(result.MatchId)!.Anonymized);
    }

    [Fact]
    public async Task UnknownMatchIdGetsAStableNegativeSyntheticId()
    {
        using var fixture = new IngestFixture();
        var parsed = WriteParsed(fixture);
        var request = new PipelineRequest
        {
            ParsedJsonPath = parsed,
            WorkDirectory = fixture.NewDirectory("w"),
            LogsDirectory = fixture.NewDirectory("l"),
            LocalSteamId = Me
        };

        var first = await new IngestPipeline(fixture.Store).RunAsync(request);
        var second = await new IngestPipeline(fixture.Store).RunAsync(request);

        Assert.True(first.MatchId < 0);
        Assert.Equal(first.MatchId, second.MatchId);
        Assert.Single(fixture.Store.ListMatches());
    }

    [Fact]
    public async Task MissingDemoFileIsReportedClearly()
    {
        using var fixture = new IngestFixture();
        var request = new PipelineRequest
        {
            DemoPath = Path.Combine(fixture.Dir, "nope.dem"),
            WorkDirectory = fixture.NewDirectory("w"),
            LogsDirectory = fixture.NewDirectory("l")
        };

        await Assert.ThrowsAsync<FileNotFoundException>(() => new IngestPipeline(fixture.Store).RunAsync(request));
    }

    [Fact]
    public async Task EndToEndStorageThenRetentionRemovesIntermediatesAndKeepsStatistics()
    {
        using var fixture = new IngestFixture();
        var request = Request(fixture, WriteParsed(fixture));
        File.WriteAllText(Path.Combine(request.WorkDirectory, "cs2_fused.json"), "{}");
        var demo = fixture.File("replays/match730_003851300034771419495_0734519184_388.dem");

        var result = await new IngestPipeline(fixture.Store).RunAsync(request);
        var report = new Retention(fixture.Store).CleanupAfterSuccess(result.MatchId, request.WorkDirectory, demo, null, keepDemo: false);

        Assert.Null(report.Skipped);
        Assert.False(Directory.Exists(request.WorkDirectory));
        Assert.False(File.Exists(demo));
        Assert.Equal(2, fixture.Store.CountRows(result.MatchId).Documents);
    }
}

public sealed class LegacySessionPlanTests
{
    [Fact]
    public void ParsedJsonWithLogsIsMigratable()
    {
        using var fixture = new IngestFixture();
        var dir = fixture.NewDirectory("session");
        File.WriteAllText(Path.Combine(dir, "cs2_demo_parsed.json"), "{}");
        File.WriteAllText(Path.Combine(dir, "cs2_features_a.json"), "{}");
        File.WriteAllBytes(Path.Combine(dir, "mouse_log.mll.gz"), new byte[] { 1 });

        var plan = LegacySessions.Plan(dir);

        Assert.Null(plan.SkipReason);
        Assert.EndsWith("cs2_demo_parsed.json", plan.ParsedJsonPath);
        Assert.EndsWith("cs2_features_a.json", plan.FeaturesPath);
        Assert.NotNull(plan.MouseLogPath);
        Assert.NotNull(plan.EndUtc);
        Assert.Contains("features=cs2_features_a.json", plan.Describe());
    }

    [Fact]
    public void FolderWithoutDemoOrParsedJsonIsSkipped()
    {
        using var fixture = new IngestFixture();
        var dir = fixture.NewDirectory("session");
        File.WriteAllBytes(Path.Combine(dir, "mouse_log.mll.gz"), new byte[] { 1 });
        File.WriteAllText(Path.Combine(dir, "cs2_fused.json"), "{}");

        var plan = LegacySessions.Plan(dir);

        Assert.NotNull(plan.SkipReason);
        Assert.StartsWith("pominięto", plan.Describe());
    }

    [Fact]
    public void MissingFolderIsSkippedWithoutThrowing()
    {
        Assert.NotNull(LegacySessions.Plan(@"Z:\no\such\folder").SkipReason);
    }

    [Fact]
    public void DemoOnlyFolderUsesTheDemoAndHasNoFeatures()
    {
        using var fixture = new IngestFixture();
        var dir = fixture.NewDirectory("session");
        File.WriteAllText(Path.Combine(dir, "x.dem"), "d");

        var plan = LegacySessions.Plan(dir);

        Assert.Null(plan.SkipReason);
        Assert.EndsWith("x.dem", plan.DemoPath);
        Assert.Null(plan.FeaturesPath);
        Assert.Contains("przeliczone", plan.Describe());
    }
}
