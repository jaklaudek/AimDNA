using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using AimDNA.Ingest;

namespace AimDNA.Starter.Tests;

public sealed class JobRejectTests
{
    [Fact]
    public void RejectDropsJobsNobodyIsWorkingOn()
    {
        using var fixture = new IngestFixture();
        var waiting = fixture.Queue.EnqueueShareCode(SampleCodes.CodeA, approved: false, "t").Job;
        var pending = fixture.Queue.EnqueueShareCode(SampleCodes.CodeB, approved: true, "t").Job;

        Assert.True(fixture.Queue.TryReject(waiting.Id));
        Assert.True(fixture.Queue.TryReject(pending.Id));

        Assert.Equal(JobStates.Cancelled, fixture.Queue.Get(waiting.Id)!.State);
        Assert.Equal(JobStates.Cancelled, fixture.Queue.Get(pending.Id)!.State);
        Assert.Empty(fixture.Queue.List(includeTerminal: false));
    }

    [Fact]
    public void RejectLeavesRunningDownloadAndWorkerAlone()
    {
        using var fixture = new IngestFixture();
        var downloading = fixture.Queue.EnqueueShareCode(SampleCodes.CodeA, approved: true, "t").Job;
        fixture.Queue.BeginDownload(downloading.Id);
        var processing = fixture.Queue.EnqueueShareCode(SampleCodes.CodeB, approved: true, "t").Job;
        fixture.Queue.AttachDemo(processing.Id, fixture.File("p.dem"), null);
        Assert.NotNull(fixture.Queue.ClaimForProcessing());

        Assert.False(fixture.Queue.TryReject(downloading.Id));
        Assert.False(fixture.Queue.TryReject(processing.Id));
        Assert.False(fixture.Queue.TryReject(12345));
        Assert.Equal(JobStates.Downloading, fixture.Queue.Get(downloading.Id)!.State);
        Assert.Equal(JobStates.Processing, fixture.Queue.Get(processing.Id)!.State);
    }

    [Fact]
    public void FailedJobCanBeDismissedAndRejectedMatchIsNotQueuedAgain()
    {
        using var fixture = new IngestFixture();
        var job = fixture.Queue.EnqueueShareCode(SampleCodes.CodeA, approved: true, "t").Job;
        for (var i = 0; i < JobQueue.MaxAttempts; i++)
        {
            fixture.Queue.Fail(job.Id, "boom", JobStates.DemoPending);
        }

        Assert.Equal(JobStates.Failed, fixture.Queue.Get(job.Id)!.State);
        Assert.True(fixture.Queue.TryReject(job.Id));

        var (again, created) = fixture.Queue.EnqueueShareCode(SampleCodes.CodeA, approved: false, "t");
        Assert.False(created);
        Assert.Equal(JobStates.Cancelled, again.State);
    }
}

public sealed class BridgeJobActionTests
{
    [Fact]
    public async Task ApproveIsForwardedToTheLoggerOverThePipe()
    {
        using var fixture = new BridgeFixture();
        fixture.StartServer();

        var result = await fixture.Client.JobActionAsync("approve", 7);

        Assert.True(result.Ok);
        Assert.True(result.Data!.Ok);
        var request = Assert.Single(fixture.Handler.JobRequests);
        Assert.Equal(new BridgeJobRequest("approve", 7), request);
    }

    [Fact]
    public async Task ApproveAllNeedsNoJobId()
    {
        using var fixture = new BridgeFixture();
        fixture.Handler.OnJob = _ => new BridgeJobResult(true, 2, "Zatwierdzono: 2.");
        fixture.StartServer();

        var result = await fixture.Client.JobActionAsync("approveAll", null);

        Assert.Equal(2, result.Data!.Changed);
    }

    [Theory]
    [InlineData("drop-database", 1)]
    [InlineData("approve", -5)]
    [InlineData("reject", 0)]
    public async Task UnknownActionOrMissingJobNeverReachesTheHandler(string action, int jobId)
    {
        using var fixture = new BridgeFixture();
        fixture.StartServer();

        var result = await fixture.Client.JobActionAsync(action, jobId);

        Assert.False(result.Ok);
        Assert.Empty(fixture.Handler.JobRequests);
    }

    [Fact]
    public async Task WrongTokenIsRefusedForJobActionsToo()
    {
        using var fixture = new BridgeFixture();
        fixture.StartServer("right-token");
        File.WriteAllText(fixture.InfoPath, File.ReadAllText(fixture.InfoPath).Replace("right-token", "wrong-token"));

        var result = await fixture.Client.JobActionAsync("approveAll", null);

        Assert.Equal(BridgeOutcome.Unauthorized, result.Outcome);
        Assert.Empty(fixture.Handler.JobRequests);
    }
}

public sealed class CoordinatorJobActionTests
{
    private static CoordinatorFixture Create()
    {
        var fixture = new CoordinatorFixture(IngestMode.Notify);
        var app = fixture.Store.Load();
        app.EffectiveIngest.ReplaysDirectory = Directory.CreateDirectory(Path.Combine(fixture.Dir, "replays")).FullName;
        fixture.Store.Save(app);
        return fixture;
    }

    private static JobQueue Queue(CoordinatorFixture fixture) =>
        new(IngestDb.OpenReadWrite(Path.Combine(fixture.Dir, "matches.db")));

    [Fact]
    public async Task ApproveMovesTheMatchOnAndRefusesAnythingNotWaiting()
    {
        using var fixture = Create();
        var queue = Queue(fixture);
        var job = queue.EnqueueShareCode(SampleCodes.CodeA, approved: false, "t").Job;

        var first = await fixture.Coordinator.JobActionAsync(new BridgeJobRequest("approve", job.Id), CancellationToken.None);
        var second = await fixture.Coordinator.JobActionAsync(new BridgeJobRequest("approve", job.Id), CancellationToken.None);

        Assert.True(first.Ok);
        Assert.Equal(1, first.Changed);
        Assert.True(queue.Get(job.Id)!.Approved);
        Assert.False(second.Ok);
        Assert.Equal(0, second.Changed);
        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public async Task ApproveAllApprovesEveryWaitingMatch()
    {
        using var fixture = Create();
        var queue = Queue(fixture);
        var a = queue.EnqueueShareCode(SampleCodes.CodeA, approved: false, "t").Job;
        var b = queue.EnqueueShareCode(SampleCodes.CodeB, approved: false, "t").Job;

        var result = await fixture.Coordinator.JobActionAsync(new BridgeJobRequest("approveAll", null), CancellationToken.None);

        Assert.Equal(2, result.Changed);
        Assert.True(queue.Get(a.Id)!.Approved);
        Assert.True(queue.Get(b.Id)!.Approved);
        Assert.Equal(0, fixture.Coordinator.PendingApprovalCount());
        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public async Task RejectAndRetryFollowTheJobState()
    {
        using var fixture = Create();
        var queue = Queue(fixture);
        var waiting = queue.EnqueueShareCode(SampleCodes.CodeA, approved: false, "t").Job;
        var failing = queue.EnqueueShareCode(SampleCodes.CodeB, approved: true, "t").Job;
        for (var i = 0; i < JobQueue.MaxAttempts; i++)
        {
            queue.Fail(failing.Id, "demo uszkodzone", JobStates.DemoPending);
        }

        var retryWaiting = await fixture.Coordinator.JobActionAsync(new BridgeJobRequest("retry", waiting.Id), CancellationToken.None);
        var retryFailed = await fixture.Coordinator.JobActionAsync(new BridgeJobRequest("retry", failing.Id), CancellationToken.None);
        var reject = await fixture.Coordinator.JobActionAsync(new BridgeJobRequest("reject", waiting.Id), CancellationToken.None);
        var missing = await fixture.Coordinator.JobActionAsync(new BridgeJobRequest("reject", 999), CancellationToken.None);

        Assert.False(retryWaiting.Ok);
        Assert.True(retryFailed.Ok);
        Assert.Equal(JobStates.DemoPending, queue.Get(failing.Id)!.State);
        Assert.Equal(0, queue.Get(failing.Id)!.Attempts);
        Assert.True(reject.Ok);
        Assert.Equal(JobStates.Cancelled, queue.Get(waiting.Id)!.State);
        Assert.False(missing.Ok);
        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public void TrayDialogApprovesPendingMatches()
    {
        using var fixture = Create();
        var queue = Queue(fixture);
        queue.EnqueueShareCode(SampleCodes.CodeA, approved: false, "t");
        queue.EnqueueShareCode(SampleCodes.CodeB, approved: false, "t");

        Assert.Equal(2, fixture.Coordinator.PendingApprovalCount());
        var text = fixture.Coordinator.ApprovePending();

        Assert.Contains("2", text);
        Assert.Equal(0, fixture.Coordinator.PendingApprovalCount());
        Assert.Contains("Nic nie czeka", fixture.Coordinator.ApprovePending());
        SqliteConnection.ClearAllPools();
    }
}

public sealed class MatchTimeIsTheMatchStartTests
{
    private const ulong Me = 76561198294090615UL;

    [Fact]
    public async Task EndOfTheMatchIsStartPlusDemoLength()
    {
        using var fixture = new IngestFixture();
        var parsed = fixture.File("parsed.json", $$"""
            {
              "MapName": "de_mirage", "TickRate": 64, "PlaybackTimeSeconds": 1500,
              "RoundStartTicks": [100],
              "Players": [{"Name": "me", "SteamId": {{Me}}, "Team": "CounterTerrorist"}],
              "BehavioralProfiles": [{"PlayerName": "me", "Kills": 0, "Deaths": 0, "Adr": 0, "HeadshotPercent": 0}],
              "CombatEvents": [], "EconomySnapshots": [], "RoundEndEvents": [], "PlayerStateSamples": []
            }
            """);
        var start = new DateTimeOffset(2026, 11, 1, 20, 0, 0, TimeSpan.Zero);

        var result = await new IngestPipeline(fixture.Store).RunAsync(new PipelineRequest
        {
            ParsedJsonPath = parsed,
            WorkDirectory = fixture.NewDirectory("work"),
            LogsDirectory = fixture.NewDirectory("logs"),
            LocalSteamId = Me,
            MatchId = 42,
            MatchStartUtc = start,
            Source = "test"
        });

        var row = fixture.Store.GetMatch(result.MatchId)!;
        Assert.Equal(start + TimeSpan.FromSeconds(1500), row.EndedUtc);
    }
}

public sealed class MatchListQueueTests
{
    [Fact]
    public async Task QueueShowsActionsProgressAndTheReasonOfAFailure()
    {
        using var web = new WebFixture();
        var dir = Path.GetDirectoryName(web.BridgeInfoPath)!;
        var db = IngestDb.OpenReadWrite(Path.Combine(dir, "matches.db"));
        var queue = new JobQueue(db);
        queue.EnqueueShareCode(SampleCodes.CodeA, approved: false, "t");
        var failed = queue.EnqueueShareCode(SampleCodes.CodeB, approved: true, "t").Job;
        for (var i = 0; i < JobQueue.MaxAttempts; i++)
        {
            queue.Fail(failed.Id, "Parser Go zakończył się kodem 3", JobStates.DemoPending);
        }

        using var client = web.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://localhost") });
        var html = WebUtility.HtmlDecode(await client.GetStringAsync("/matches"));

        Assert.Contains("Zatwierdź wszystkie (1)", html);
        Assert.Contains("Zatwierdź</button>", html);
        Assert.Contains("Odrzuć</button>", html);
        Assert.Contains("Ponów</button>", html);
        Assert.Contains("Parser Go zakończył się kodem 3", html);
        Assert.Contains("czeka na zatwierdzenie", html);
        Assert.Contains("Parsowanie", html);
        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public async Task ApprovingWithoutTheLoggerGivesAClearMessage()
    {
        using var web = new WebFixture();
        var link = web.Services.GetRequiredService<AimDNA.Starter.Web.LoggerLinkService>();

        var (ok, message) = await link.JobActionAsync("approveAll", null);

        Assert.False(ok);
        Assert.Contains("zasobniku", message);
    }
}
