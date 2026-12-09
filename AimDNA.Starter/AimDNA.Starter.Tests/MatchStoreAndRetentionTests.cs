using Microsoft.Data.Sqlite;
using AimDNA.Ingest;

namespace AimDNA.Starter.Tests;

public sealed class MatchStoreTests
{
    [Fact]
    public void NewDatabaseIsMigratedToTheCurrentSchema()
    {
        using var fixture = new IngestFixture();

        Assert.Equal(IngestDb.CurrentSchemaVersion, fixture.Db.UserVersion());
        Assert.Equal(IngestDb.CurrentSchemaVersion, IngestDb.OpenReadWrite(fixture.Db.Path).UserVersion());
    }

    [Fact]
    public void ReadOnlyOpenReturnsNullForAMissingFileAndRejectsWrites()
    {
        using var fixture = new IngestFixture();
        Assert.Null(IngestDb.OpenReadOnly(Path.Combine(fixture.Dir, "nope.db")));

        fixture.Store.SaveMatch(SampleCodes.Match(1));
        var readOnly = new MatchStore(IngestDb.OpenReadOnly(fixture.Db.Path)!);

        Assert.Single(readOnly.ListMatches());
        Assert.ThrowsAny<SqliteException>(() => readOnly.SetChain("1", SampleCodes.Premier));
    }

    [Fact]
    public void SavedMatchRoundTripsThroughListAndGet()
    {
        using var fixture = new IngestFixture();
        var write = SampleCodes.Match(42);
        write.ShareCode = SampleCodes.Premier;
        write.Anonymized = true;
        fixture.Store.SaveMatch(write);

        var row = fixture.Store.GetMatch(42)!;

        Assert.Equal("de_dust2", row.MapName);
        Assert.Equal(13, row.ScoreLocal);
        Assert.Equal(7, row.ScoreEnemy);
        Assert.Equal("win", row.Result);
        Assert.Equal("me", row.LocalPlayerName);
        Assert.Equal(SyncStatuses.Ok, row.SyncStatus);
        Assert.Equal(61.5, row.Overall);
        Assert.Equal("Trader", row.Archetype);
        Assert.True(row.Anonymized);
        Assert.Equal(SampleCodes.Premier, row.ShareCode);
        Assert.Equal(write.EndedUtc, row.EndedUtc);
        Assert.Equal(row.Id, fixture.Store.ListMatches().Single().Id);
        Assert.Null(fixture.Store.GetMatch(999));
    }

    [Fact]
    public void ChildRowsAndDocumentsAreStored()
    {
        using var fixture = new IngestFixture();
        fixture.Store.SaveMatch(SampleCodes.Match(42));

        var counts = fixture.Store.CountRows(42);

        Assert.Equal(2, counts.Players);
        Assert.Equal(1, counts.Rounds);
        Assert.Equal(1, counts.Events);
        Assert.Equal(2, counts.Metrics);
        Assert.Equal(2, counts.Documents);
        Assert.Equal("{\"SchemaVersion\":\"x\"}", fixture.Store.GetDocument(42, "features"));
        Assert.Equal("{\"MapName\":\"de_dust2\"}", fixture.Store.GetDocument(42, "demo_slim"));
        Assert.Null(fixture.Store.GetDocument(42, "unknown"));
        Assert.Contains(("rt.median_ms", 310d), fixture.Store.GetMetrics(42));
    }

    [Fact]
    public void LargeDocumentsAreCompressedAndRestoredExactly()
    {
        using var fixture = new IngestFixture();
        var write = SampleCodes.Match(5);
        write.SlimJson = "{\"Events\":[" + string.Join(',', Enumerable.Range(0, 20000).Select(i => $"{{\"t\":{i},\"name\":\"zażółć gęślą jaźń\"}}")) + "]}";
        fixture.Store.SaveMatch(write);

        Assert.Equal(write.SlimJson, fixture.Store.GetDocument(5, "demo_slim"));
        Assert.True(MatchStore.Compress(write.SlimJson).Length < write.SlimJson.Length / 5);
    }

    [Fact]
    public void SavingTheSameMatchTwiceReplacesItsRows()
    {
        using var fixture = new IngestFixture();
        fixture.Store.SaveMatch(SampleCodes.Match(7));
        var second = SampleCodes.Match(7);
        second.Overall = 70;
        second.Players.RemoveAt(1);
        second.Events.Clear();
        second.Metrics.Remove("rt.median_ms");
        fixture.Store.SaveMatch(second);

        var counts = fixture.Store.CountRows(7);

        Assert.Single(fixture.Store.ListMatches());
        Assert.Equal(70, fixture.Store.GetMatch(7)!.Overall);
        Assert.Equal(1, counts.Players);
        Assert.Equal(0, counts.Events);
        Assert.Equal(1, counts.Metrics);
    }

    [Fact]
    public void SaveMatchClearsOrphanMatchFeaturesWithoutUniqueFailure()
    {
        using var fixture = new IngestFixture();
        using (var c = fixture.Db.Open())
        {
            using var off = c.CreateCommand();
            off.CommandText = "PRAGMA foreign_keys=OFF";
            off.ExecuteNonQuery();
            using var insert = c.CreateCommand();
            insert.CommandText = """
                INSERT INTO match_features (match_id, features_schema_version, config_schema_version, profile_json, summary_json)
                VALUES (11, 'orphan', NULL, '{}', '{}')
                """;
            insert.ExecuteNonQuery();
        }

        fixture.Store.SaveMatch(SampleCodes.Match(11));

        Assert.True(fixture.Store.Exists(11));
        Assert.Equal(SampleCodes.Match(11).Overall, fixture.Store.GetMatch(11)!.Overall);
    }

    [Fact]
    public void FailedSaveRollsBackCompletely()
    {
        using var fixture = new IngestFixture();
        var bad = SampleCodes.Match(9);
        bad.Players.Add(new MatchPlayerRow { SteamId = null! });

        Assert.ThrowsAny<Exception>(() => fixture.Store.SaveMatch(bad));

        Assert.False(fixture.Store.Exists(9));
        Assert.Equal(0, fixture.Store.CountRows(9).Players);
    }

    [Fact]
    public void ListIsNewestFirstAndChangeTokenTracksWrites()
    {
        using var fixture = new IngestFixture();
        var emptyToken = fixture.Store.ChangeToken();
        fixture.Store.SaveMatch(SampleCodes.Match(1, ended: new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero)));
        var afterFirst = fixture.Store.ChangeToken();
        fixture.Store.SaveMatch(SampleCodes.Match(2, ended: new DateTimeOffset(2026, 10, 5, 0, 0, 0, TimeSpan.Zero)));

        Assert.Equal(new long[] { 2, 1 }, fixture.Store.ListMatches().Select(m => m.Id).ToArray());
        Assert.NotEqual(emptyToken, afterFirst);
        Assert.NotEqual(afterFirst, fixture.Store.ChangeToken());
    }

    [Fact]
    public void DeletingAMatchRemovesItsChildren()
    {
        using var fixture = new IngestFixture();
        fixture.Store.SaveMatch(SampleCodes.Match(3));

        fixture.Store.DeleteMatch(3);

        Assert.False(fixture.Store.Exists(3));
        Assert.Equal(new MatchRowCounts(0, 0, 0, 0, 0), fixture.Store.CountRows(3));
    }

    [Fact]
    public void MetricHistoryIsOrderedByMatchDateAndSkipsNonFiniteValues()
    {
        using var fixture = new IngestFixture();
        var later = SampleCodes.Match(2, ended: new DateTimeOffset(2026, 10, 5, 0, 0, 0, TimeSpan.Zero));
        later.Metrics["profile.overall"] = 70;
        later.Metrics["bad"] = double.NaN;
        var earlier = SampleCodes.Match(1, ended: new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero));
        earlier.Metrics["profile.overall"] = 55;
        fixture.Store.SaveMatch(later);
        fixture.Store.SaveMatch(earlier);

        var history = fixture.Store.GetMetricHistory("profile.overall");

        Assert.Equal(new[] { 55d, 70d }, history.Select(h => h.Value).ToArray());
        Assert.Empty(fixture.Store.GetMetricHistory("bad"));
    }

    [Fact]
    public void DemoShaLookupFindsTheMatch()
    {
        using var fixture = new IngestFixture();
        var write = SampleCodes.Match(11);
        write.DemoSha256 = "abc123";
        fixture.Store.SaveMatch(write);

        Assert.True(fixture.Store.ExistsByDemoSha("abc123"));
        Assert.False(fixture.Store.ExistsByDemoSha("zzz"));
    }

    [Fact]
    public void ShareCodeChainCanBeSetUpdatedAndDeleted()
    {
        using var fixture = new IngestFixture();
        Assert.Null(fixture.Store.GetChain("765"));

        fixture.Store.SetChain("765", SampleCodes.Premier);
        fixture.Store.SetChain("765", SampleCodes.CodeA);
        fixture.Store.SetChain("766", SampleCodes.CodeB);

        Assert.Equal(SampleCodes.CodeA, fixture.Store.GetChain("765"));
        fixture.Store.DeleteChain("765");
        Assert.Null(fixture.Store.GetChain("765"));
        Assert.Equal(SampleCodes.CodeB, fixture.Store.GetChain("766"));
    }

    [Fact]
    public void ZeroDocumentMatchIsDetectableThroughCounts()
    {
        using var fixture = new IngestFixture();

        Assert.Equal(new MatchRowCounts(0, 0, 0, 0, 0), fixture.Store.CountRows(12345));
    }
}

public sealed class RetentionTests
{
    private const string Demo = "match730_003851300034771419495_0734519184_388.dem";

    private static (string Work, string Dem, string Info) Artifacts(IngestFixture fixture)
    {
        var work = fixture.NewDirectory("work");
        fixture.File(@"work\parsed.json");
        fixture.File(@"work\fused.json");
        return (work, fixture.File(@"replays\" + Demo), fixture.File(@"replays\" + Demo + ".info"));
    }

    [Fact]
    public void NothingIsDeletedUntilTheMatchIsInTheDatabase()
    {
        using var fixture = new IngestFixture();
        var (work, dem, info) = Artifacts(fixture);

        var report = new Retention(fixture.Store).CleanupAfterSuccess(77, work, dem, info, keepDemo: false);

        Assert.NotNull(report.Skipped);
        Assert.True(File.Exists(dem));
        Assert.True(File.Exists(info));
        Assert.True(Directory.Exists(work));
    }

    [Fact]
    public void IncompleteMatchWithoutDocumentsIsNotConsideredSaved()
    {
        using var fixture = new IngestFixture();
        var (work, dem, info) = Artifacts(fixture);
        using (var connection = fixture.Db.Open())
        {
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO matches (id, map_name, ended_utc, sync_status, schema_version, created_utc, updated_utc) VALUES (88,'de_x','2026-01-01T00:00:00Z','ok',1,'2026-01-01','2026-01-01')";
            command.ExecuteNonQuery();
        }

        var report = new Retention(fixture.Store).CleanupAfterSuccess(88, work, dem, info, keepDemo: false);

        Assert.NotNull(report.Skipped);
        Assert.True(File.Exists(dem));
    }

    [Fact]
    public void SavedMatchLosesWorkFilesAndDemoButKeepsTheDatabaseRows()
    {
        using var fixture = new IngestFixture();
        var (work, dem, info) = Artifacts(fixture);
        fixture.Store.SaveMatch(SampleCodes.Match(77));

        var report = new Retention(fixture.Store).CleanupAfterSuccess(77, work, dem, info, keepDemo: false);

        Assert.Null(report.Skipped);
        Assert.False(File.Exists(dem));
        Assert.False(File.Exists(info));
        Assert.False(Directory.Exists(work));
        Assert.Equal(3, report.Deleted.Count);
        Assert.True(fixture.Store.Exists(77));
        Assert.Equal(2, fixture.Store.CountRows(77).Documents);
    }

    [Fact]
    public void KeepDemoPreservesTheDemoFilesButStillRemovesIntermediates()
    {
        using var fixture = new IngestFixture();
        var (work, dem, info) = Artifacts(fixture);
        fixture.Store.SaveMatch(SampleCodes.Match(77));

        var report = new Retention(fixture.Store).CleanupAfterSuccess(77, work, dem, info, keepDemo: true);

        Assert.True(File.Exists(dem));
        Assert.True(File.Exists(info));
        Assert.False(Directory.Exists(work));
        Assert.Contains(dem, report.Kept);
    }

    [Fact]
    public void OnlyGameDemoArtifactsAreEverDeleted()
    {
        using var fixture = new IngestFixture();
        var precious = fixture.File("precious.docx");
        var work = fixture.NewDirectory("work");
        fixture.Store.SaveMatch(SampleCodes.Match(77));

        var report = new Retention(fixture.Store).CleanupAfterSuccess(77, work, precious, null, keepDemo: false);

        Assert.True(File.Exists(precious));
        Assert.Contains(precious, report.Kept);
    }

    [Fact]
    public void CompressedDownloadNextToTheDemoIsRemovedToo()
    {
        using var fixture = new IngestFixture();
        var dem = fixture.File(@"dl\job-1.dem");
        var bz2 = fixture.File(@"dl\job-1.dem.bz2");
        fixture.Store.SaveMatch(SampleCodes.Match(77));

        new Retention(fixture.Store).CleanupAfterSuccess(77, null, dem, null, keepDemo: false);

        Assert.False(File.Exists(dem));
        Assert.False(File.Exists(bz2));
    }

    [Theory]
    [InlineData("a.dem", true)]
    [InlineData("a.DEM", true)]
    [InlineData("a.dem.info", true)]
    [InlineData("a.dem.bz2", true)]
    [InlineData("a.json", false)]
    [InlineData("a.demo.txt", false)]
    [InlineData("mouse_log.mll.gz", false)]
    public void DemoArtifactDetection(string name, bool expected)
    {
        Assert.Equal(expected, Retention.IsDemoArtifact(@"C:\x\" + name));
    }

    [Fact]
    public void ExpiredInputLogsAreDeletedAndForgotten()
    {
        using var fixture = new IngestFixture();
        var mouse = fixture.File("mouse_log.mll.gz");
        var keyboard = fixture.File("keyboard_log.csv.gz");
        var fresh = fixture.File("mouse_fresh.mll.gz");
        fixture.Store.SaveMatch(SampleCodes.Match(1));
        fixture.Store.UpsertSession("old", null, null, mouse, keyboard);
        fixture.Store.UpsertSession("new", null, null, fresh, null);
        fixture.Store.MarkSessionIngested("old", 1, fixture.Clock.Now().AddDays(30));
        fixture.Store.MarkSessionIngested("new", 1, fixture.Clock.Now().AddDays(30));
        var retention = new Retention(fixture.Store, fixture.Clock.Now);

        Assert.Equal(0, retention.PurgeExpiredLogs());
        Assert.True(File.Exists(mouse));

        fixture.Clock.Advance(TimeSpan.FromDays(31));
        fixture.Store.MarkSessionIngested("new", 1, fixture.Clock.Now().AddDays(30));

        Assert.Equal(2, retention.PurgeExpiredLogs());
        Assert.False(File.Exists(mouse));
        Assert.False(File.Exists(keyboard));
        Assert.True(File.Exists(fresh));
        Assert.DoesNotContain(fixture.Store.SessionsDueForDeletion(fixture.Clock.Now().AddYears(1)), s => s.Guid == "old");
    }

    [Fact]
    public void SessionsThatWereNeverIngestedKeepTheirLogs()
    {
        using var fixture = new IngestFixture();
        var mouse = fixture.File("mouse_log.mll.gz");
        fixture.Store.UpsertSession("pending", null, null, mouse, null);

        fixture.Clock.Advance(TimeSpan.FromDays(365));

        Assert.Equal(0, new Retention(fixture.Store, fixture.Clock.Now).PurgeExpiredLogs());
        Assert.True(File.Exists(mouse));
    }

    [Fact]
    public void FailedJobsLoseTheirDemoAfterTheRetentionPeriod()
    {
        using var fixture = new IngestFixture();
        var job = fixture.Queue.EnqueueShareCode(SampleCodes.CodeA, approved: true, "t").Job;
        var dem = fixture.File(@"dl\job.dem");
        fixture.Queue.AttachDemo(job.Id, dem, null);
        for (var i = 0; i < JobQueue.MaxAttempts; i++)
        {
            fixture.Queue.Fail(job.Id, "x", JobStates.Downloaded);
        }

        var retention = new Retention(fixture.Store, fixture.Clock.Now);
        Assert.Equal(0, retention.PurgeFailedDemos(fixture.Queue.List(), 7));
        Assert.True(File.Exists(dem));

        fixture.Clock.Advance(TimeSpan.FromDays(8));
        Assert.Equal(1, retention.PurgeFailedDemos(fixture.Queue.List(), 7));
        Assert.False(File.Exists(dem));
    }
}
