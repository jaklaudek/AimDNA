using AimDNA.Ingest;

namespace AimDNA.Starter.Tests;

public sealed class JobQueueTests
{
    [Fact]
    public void EnqueueShareCodeIsIdempotentPerMatch()
    {
        using var fixture = new IngestFixture();

        var (first, created) = fixture.Queue.EnqueueShareCode(SampleCodes.Premier, approved: false, "steam-web-api");
        var (second, createdAgain) = fixture.Queue.EnqueueShareCode(SampleCodes.Premier, approved: true, "other");

        Assert.True(created);
        Assert.False(createdAgain);
        Assert.Equal(first.Id, second.Id);
        Assert.Single(fixture.Queue.List());
        Assert.Equal(3851295651757294089L, first.MatchId);
        Assert.Equal(3851300034771419495UL, first.ReservationId);
        Assert.Equal((ushort)57232, first.Token);
        Assert.Equal(SampleCodes.Premier, first.ShareCode);
    }

    [Fact]
    public void ApprovedJobsWaitForTheDemoAndOthersWaitForTheUser()
    {
        using var fixture = new IngestFixture();

        var approved = fixture.Queue.EnqueueShareCode(SampleCodes.CodeA, approved: true, "t").Job;
        var waiting = fixture.Queue.EnqueueShareCode(SampleCodes.CodeB, approved: false, "t").Job;

        Assert.Equal(JobStates.DemoPending, approved.State);
        Assert.True(approved.Approved);
        Assert.Equal(JobStates.Discovered, waiting.State);
        Assert.False(waiting.Approved);
    }

    [Fact]
    public void ApproveMovesDiscoveredJobToPendingOrDownloadedDependingOnTheDemo()
    {
        using var fixture = new IngestFixture();
        var noDemo = fixture.Queue.EnqueueShareCode(SampleCodes.CodeA, approved: false, "t").Job;
        var withDemo = fixture.Queue.EnqueueShareCode(SampleCodes.CodeB, approved: false, "t").Job;
        fixture.Queue.AttachDemo(withDemo.Id, fixture.File("b.dem"), null);

        Assert.Equal(JobStates.Discovered, fixture.Queue.Get(withDemo.Id)!.State);
        fixture.Queue.Approve(noDemo.Id);
        fixture.Queue.Approve(withDemo.Id);

        Assert.Equal(JobStates.DemoPending, fixture.Queue.Get(noDemo.Id)!.State);
        Assert.Equal(JobStates.Downloaded, fixture.Queue.Get(withDemo.Id)!.State);
    }

    [Fact]
    public void ApproveAllDiscoveredReturnsTheCount()
    {
        using var fixture = new IngestFixture();
        fixture.Queue.EnqueueShareCode(SampleCodes.CodeA, approved: false, "t");
        fixture.Queue.EnqueueShareCode(SampleCodes.CodeB, approved: false, "t");
        fixture.Queue.EnqueueShareCode(SampleCodes.Premier, approved: true, "t");

        Assert.Equal(2, fixture.Queue.ApproveAllDiscovered());
        Assert.Equal(0, fixture.Queue.ApproveAllDiscovered());
        Assert.Empty(fixture.Queue.InState(JobStates.Discovered));
    }

    [Fact]
    public void ApprovedJobWithDemoIsDownloadedAndClaimedExactlyOnce()
    {
        using var fixture = new IngestFixture();
        var job = fixture.Queue.EnqueueShareCode(SampleCodes.CodeA, approved: true, "t").Job;

        Assert.Null(fixture.Queue.ClaimForProcessing());

        fixture.Queue.AttachDemo(job.Id, fixture.File("a.dem"), null, fixture.Clock.Now());
        var claimed = fixture.Queue.ClaimForProcessing();

        Assert.NotNull(claimed);
        Assert.Equal(job.Id, claimed!.Id);
        Assert.Equal(JobStates.Processing, claimed.State);
        Assert.Null(fixture.Queue.ClaimForProcessing());
    }

    [Fact]
    public void UnapprovedJobIsNeverClaimed()
    {
        using var fixture = new IngestFixture();
        var job = fixture.Queue.EnqueueShareCode(SampleCodes.CodeA, approved: false, "t").Job;
        fixture.Queue.AttachDemo(job.Id, fixture.File("a.dem"), null);

        Assert.Null(fixture.Queue.ClaimForProcessing());
    }

    [Fact]
    public void JobsAreClaimedOldestFirst()
    {
        using var fixture = new IngestFixture();
        var a = fixture.Queue.EnqueueShareCode(SampleCodes.CodeA, approved: true, "t").Job;
        var b = fixture.Queue.EnqueueShareCode(SampleCodes.CodeB, approved: true, "t").Job;
        fixture.Queue.AttachDemo(b.Id, fixture.File("b.dem"), null);
        fixture.Queue.AttachDemo(a.Id, fixture.File("a.dem"), null);

        Assert.Equal(a.Id, fixture.Queue.ClaimForProcessing()!.Id);
        Assert.Equal(b.Id, fixture.Queue.ClaimForProcessing()!.Id);
    }

    [Fact]
    public void FailureBacksOffAndGivesUpAfterTheMaximumAttempts()
    {
        using var fixture = new IngestFixture();
        var job = fixture.Queue.EnqueueShareCode(SampleCodes.CodeA, approved: true, "t").Job;
        fixture.Queue.AttachDemo(job.Id, fixture.File("a.dem"), null);
        fixture.Queue.ClaimForProcessing();

        var afterFirst = fixture.Queue.Fail(job.Id, "boom", JobStates.Downloaded);

        Assert.Equal(JobStates.Downloaded, afterFirst.State);
        Assert.Equal(1, afterFirst.Attempts);
        Assert.Equal(fixture.Clock.Now() + TimeSpan.FromMinutes(1), afterFirst.NextTryUtc);
        Assert.Equal("boom", afterFirst.LastError);
        Assert.Null(fixture.Queue.ClaimForProcessing());

        fixture.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.NotNull(fixture.Queue.ClaimForProcessing());

        IngestJob last = afterFirst;
        for (var i = 1; i < JobQueue.MaxAttempts; i++)
        {
            last = fixture.Queue.Fail(job.Id, "boom", JobStates.Downloaded);
        }

        Assert.Equal(JobStates.Failed, last.State);
        Assert.Equal(JobQueue.MaxAttempts, last.Attempts);
        Assert.Null(last.NextTryUtc);
    }

    [Fact]
    public void BackoffScheduleGrowsAndSaturates()
    {
        Assert.Equal(TimeSpan.FromMinutes(1), JobQueue.Backoff(1));
        Assert.Equal(TimeSpan.FromMinutes(5), JobQueue.Backoff(2));
        Assert.Equal(TimeSpan.FromMinutes(15), JobQueue.Backoff(3));
        Assert.Equal(TimeSpan.FromHours(1), JobQueue.Backoff(4));
        Assert.Equal(TimeSpan.FromHours(3), JobQueue.Backoff(5));
        Assert.Equal(TimeSpan.FromHours(6), JobQueue.Backoff(6));
        Assert.Equal(TimeSpan.FromHours(6), JobQueue.Backoff(50));
        Assert.Equal(TimeSpan.FromMinutes(1), JobQueue.Backoff(0));
    }

    [Fact]
    public void RecoverInterruptedReturnsJobsToThePreviousStage()
    {
        using var fixture = new IngestFixture();
        var processing = fixture.Queue.EnqueueShareCode(SampleCodes.CodeA, approved: true, "t").Job;
        var downloading = fixture.Queue.EnqueueShareCode(SampleCodes.CodeB, approved: true, "t").Job;
        fixture.Queue.AttachDemo(processing.Id, fixture.File("a.dem"), null);
        fixture.Queue.ClaimForProcessing();
        fixture.Queue.BeginDownload(downloading.Id);

        Assert.Equal(2, fixture.Queue.RecoverInterrupted());

        Assert.Equal(JobStates.Downloaded, fixture.Queue.Get(processing.Id)!.State);
        Assert.Equal(JobStates.DemoPending, fixture.Queue.Get(downloading.Id)!.State);
        Assert.Equal(0, fixture.Queue.RecoverInterrupted());
    }

    [Fact]
    public void StaleJobsExpireButActiveOnesDoNot()
    {
        using var fixture = new IngestFixture();
        var old = fixture.Queue.EnqueueShareCode(SampleCodes.CodeA, approved: true, "t").Job;
        fixture.Clock.Advance(TimeSpan.FromDays(20));
        var recent = fixture.Queue.EnqueueShareCode(SampleCodes.CodeB, approved: true, "t").Job;
        fixture.Clock.Advance(TimeSpan.FromDays(15));

        Assert.Equal(1, fixture.Queue.ExpireStale(TimeSpan.FromDays(30)));

        Assert.Equal(JobStates.Expired, fixture.Queue.Get(old.Id)!.State);
        Assert.Equal(JobStates.DemoPending, fixture.Queue.Get(recent.Id)!.State);
    }

    [Fact]
    public void DownloadedJobsAreNotExpired()
    {
        using var fixture = new IngestFixture();
        var job = fixture.Queue.EnqueueShareCode(SampleCodes.CodeA, approved: true, "t").Job;
        fixture.Queue.AttachDemo(job.Id, fixture.File("a.dem"), null);
        fixture.Clock.Advance(TimeSpan.FromDays(60));

        Assert.Equal(0, fixture.Queue.ExpireStale(TimeSpan.FromDays(30)));
    }

    [Fact]
    public void RetryRestoresTheStageThatMatchesTheFilesOnDisk()
    {
        using var fixture = new IngestFixture();
        var job = fixture.Queue.EnqueueShareCode(SampleCodes.CodeA, approved: true, "t").Job;
        var demo = fixture.File("a.dem");
        fixture.Queue.AttachDemo(job.Id, demo, null);
        for (var i = 0; i < JobQueue.MaxAttempts; i++)
        {
            fixture.Queue.Fail(job.Id, "x", JobStates.Downloaded);
        }

        Assert.Equal(JobStates.Failed, fixture.Queue.Get(job.Id)!.State);
        fixture.Queue.Retry(job.Id);
        var retried = fixture.Queue.Get(job.Id)!;
        Assert.Equal(JobStates.Downloaded, retried.State);
        Assert.Equal(0, retried.Attempts);

        File.Delete(demo);
        fixture.Queue.Fail(job.Id, "x", JobStates.Downloaded);
        fixture.Queue.Retry(job.Id);
        Assert.Equal(JobStates.DemoPending, fixture.Queue.Get(job.Id)!.State);
    }

    [Fact]
    public void TriggersAreCountedAndTimestamped()
    {
        using var fixture = new IngestFixture();
        var job = fixture.Queue.EnqueueShareCode(SampleCodes.CodeA, approved: true, "t").Job;

        fixture.Queue.RegisterTrigger(job.Id);
        fixture.Clock.Advance(TimeSpan.FromMinutes(13));
        fixture.Queue.RegisterTrigger(job.Id);

        var updated = fixture.Queue.Get(job.Id)!;
        Assert.Equal(2, updated.TriggerCount);
        Assert.Equal(fixture.Clock.Now(), updated.LastTriggerUtc);
    }

    [Fact]
    public void FullLifecycleEndsCleanedAndDropsOutOfTheActiveList()
    {
        using var fixture = new IngestFixture();
        var job = fixture.Queue.EnqueueShareCode(SampleCodes.CodeA, approved: true, "t").Job;
        fixture.Queue.SetDemoUrl(job.Id, "http://replay1.valve.net/730/x.dem.bz2", fixture.Clock.Now());
        fixture.Queue.AttachDemo(job.Id, fixture.File("a.dem"), null);
        fixture.Queue.ClaimForProcessing();
        fixture.Queue.SetStep(job.Id, "features");
        Assert.Equal("features", fixture.Queue.Get(job.Id)!.Step);

        fixture.Queue.MarkStored(job.Id);
        Assert.Equal(JobStates.Stored, fixture.Queue.Get(job.Id)!.State);
        fixture.Queue.MarkCleaned(job.Id);

        Assert.Equal(JobStates.Cleaned, fixture.Queue.Get(job.Id)!.State);
        Assert.Empty(fixture.Queue.List(includeTerminal: false));
        Assert.Single(fixture.Queue.List());
    }

    [Fact]
    public void ReplayJobsAreCreatedFromDemInfoAndDeduplicatedByMatchId()
    {
        using var fixture = new IngestFixture();
        var name = ReplayFileName.TryParse("match730_003851300034771419495_0734519184_388.dem")!;
        var info = new DemoInfo(3851295651757294089UL, 1793401373, 734519184, 3851300034771419495UL, null);

        var (job, created) = fixture.Queue.EnqueueReplay(info, name, fixture.File("r.dem"), null, approved: true);
        var (same, createdAgain) = fixture.Queue.EnqueueReplay(info, name, fixture.File("r.dem"), null, approved: true);

        Assert.True(created);
        Assert.False(createdAgain);
        Assert.Equal(job.Id, same.Id);
        Assert.Equal(JobStates.Downloaded, job.State);
        Assert.Equal("replays", job.Source);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1793401373), job.MatchTimeUtc);
    }

    [Fact]
    public void ReplayJobForAKnownShareCodeReusesTheExistingJob()
    {
        using var fixture = new IngestFixture();
        var existing = fixture.Queue.EnqueueShareCode(SampleCodes.Premier, approved: false, "t").Job;
        var name = ReplayFileName.TryParse("match730_003851300034771419495_0734519184_388.dem")!;
        var info = new DemoInfo(3851295651757294089UL, 0, 734519184, 3851300034771419495UL, null);

        var (job, created) = fixture.Queue.EnqueueReplay(info, name, fixture.File("r.dem"), null, approved: true);

        Assert.False(created);
        Assert.Equal(existing.Id, job.Id);
    }

    [Fact]
    public void UnapprovedReplayJobWaitsForTheUser()
    {
        using var fixture = new IngestFixture();
        var name = ReplayFileName.TryParse("match730_000000000000000000007_0000000001_1.dem")!;

        var (job, _) = fixture.Queue.EnqueueReplay(null, name, fixture.File("r.dem"), null, approved: false);

        Assert.Equal(JobStates.Discovered, job.State);
        Assert.Null(job.MatchId);
        Assert.Null(fixture.Queue.ClaimForProcessing());
        fixture.Queue.Approve(job.Id);
        Assert.Equal(JobStates.Downloaded, fixture.Queue.Get(job.Id)!.State);
    }

    [Fact]
    public void JobsSurviveReopeningTheDatabase()
    {
        using var fixture = new IngestFixture();
        var job = fixture.Queue.EnqueueShareCode(SampleCodes.CodeA, approved: true, "t").Job;
        fixture.Queue.MarkNotified(job.Id);
        fixture.Queue.SetNeedsManual(job.Id, true);

        var reopened = new JobQueue(IngestDb.OpenReadWrite(fixture.Db.Path));

        var loaded = reopened.Get(job.Id)!;
        Assert.True(loaded.Notified);
        Assert.True(loaded.NeedsManual);
        Assert.Equal(SampleCodes.CodeA, loaded.ShareCode);
    }
}

public sealed class IngestPolicyTests
{
    private static IngestJob Job(IngestFixture fixture, string code = SampleCodes.CodeA, bool approved = true)
    {
        var job = fixture.Queue.EnqueueShareCode(code, approved, "t").Job;
        return job;
    }

    private static IngestSettings Settings(IngestMode mode = IngestMode.Auto, bool heavyAfterClose = true, bool viaCs2 = true) =>
        new() { Mode = mode, HeavyStepsOnlyWhenCs2Closed = heavyAfterClose, AutoDownloadViaCs2 = viaCs2 };

    [Theory]
    [InlineData(IngestMode.Auto, true, false, false, true)]
    [InlineData(IngestMode.Auto, true, true, false, false)]
    [InlineData(IngestMode.Auto, true, false, true, false)]
    [InlineData(IngestMode.Auto, false, true, true, true)]
    [InlineData(IngestMode.Notify, true, false, false, true)]
    [InlineData(IngestMode.Off, false, false, false, false)]
    public void WorkerStartsOnlyWhenTheModeAndGameStateAllowIt(IngestMode mode, bool heavyAfterClose, bool cs2, bool inMatch, bool expected)
    {
        Assert.Equal(expected, IngestPolicies.CanStartWorker(Settings(mode, heavyAfterClose), cs2, inMatch, null));
    }

    [Fact]
    public void ManualJobWorkerMayRunEvenWhenIngestOffOrCs2Open()
    {
        using var fixture = new IngestFixture();
        var demo = Path.Combine(fixture.Dir, "demo.dem");
        File.WriteAllBytes(demo, "PBDEMS2\0"u8.ToArray());
        var job = fixture.Queue.EnqueueManual(demo, new ManualJobPayload());
        Assert.True(IngestPolicies.CanStartWorker(
            Settings(IngestMode.Off), cs2Running: true, inMatch: true, job));
    }

    [Fact]
    public void PeekNextApprovedDownloadedSeesDueDownloadedJob()
    {
        using var fixture = new IngestFixture();
        var demo = Path.Combine(fixture.Dir, "demo.dem");
        File.WriteAllBytes(demo, "PBDEMS2\0"u8.ToArray());
        var job = fixture.Queue.EnqueueManual(demo, new ManualJobPayload());
        Assert.NotNull(fixture.Queue.PeekNextApprovedDownloaded());
        Assert.Equal(job.Id, fixture.Queue.PeekNextApprovedDownloaded()!.Id);
    }

    [Fact]
    public void Cs2DownloadIsTriggeredForTheNewestPendingJobOnly()
    {
        using var fixture = new IngestFixture();
        var older = Job(fixture, SampleCodes.CodeA);
        var newest = Job(fixture, SampleCodes.CodeB);
        var now = fixture.Clock.Now();

        Assert.True(IngestPolicies.ShouldTriggerCs2Download(newest, newest, Settings(), now, cs2Running: true, inMatch: false));
        Assert.False(IngestPolicies.ShouldTriggerCs2Download(older, newest, Settings(), now, cs2Running: true, inMatch: false));
    }

    [Fact]
    public void Cs2DownloadNeverLaunchesTheGameOrInterruptsAMatch()
    {
        using var fixture = new IngestFixture();
        var job = Job(fixture);
        var now = fixture.Clock.Now();

        Assert.False(IngestPolicies.ShouldTriggerCs2Download(job, job, Settings(), now, cs2Running: false, inMatch: false));
        Assert.False(IngestPolicies.ShouldTriggerCs2Download(job, job, Settings(), now, cs2Running: true, inMatch: true));
        Assert.False(IngestPolicies.ShouldTriggerCs2Download(job, job, Settings(viaCs2: false), now, cs2Running: true, inMatch: false));
        Assert.False(IngestPolicies.ShouldTriggerCs2Download(job, job, Settings(IngestMode.Off), now, cs2Running: true, inMatch: false));
    }

    [Fact]
    public void Cs2DownloadNeedsApprovalAndAShareCode()
    {
        using var fixture = new IngestFixture();
        var waiting = Job(fixture, approved: false);

        Assert.False(IngestPolicies.ShouldTriggerCs2Download(waiting, waiting, Settings(IngestMode.Notify), fixture.Clock.Now(), true, false));
    }

    [Fact]
    public void Cs2DownloadHonoursCooldownAndMaximumTriggers()
    {
        using var fixture = new IngestFixture();
        var job = Job(fixture);
        fixture.Queue.RegisterTrigger(job.Id);

        var afterOne = fixture.Queue.Get(job.Id)!;
        Assert.False(IngestPolicies.ShouldTriggerCs2Download(afterOne, afterOne, Settings(), fixture.Clock.Now(), true, false));

        fixture.Clock.Advance(IngestPolicies.TriggerCooldown + TimeSpan.FromSeconds(1));
        Assert.True(IngestPolicies.ShouldTriggerCs2Download(afterOne, afterOne, Settings(), fixture.Clock.Now(), true, false));

        fixture.Queue.RegisterTrigger(job.Id);
        fixture.Clock.Advance(IngestPolicies.TriggerCooldown + TimeSpan.FromSeconds(1));
        var afterTwo = fixture.Queue.Get(job.Id)!;
        Assert.Equal(IngestPolicies.MaxCs2Triggers, afterTwo.TriggerCount);
        Assert.False(IngestPolicies.ShouldTriggerCs2Download(afterTwo, afterTwo, Settings(), fixture.Clock.Now(), true, false));
    }

    [Fact]
    public void ManualDownloadIsRequestedOnlyAfterAutomaticAttemptsFailed()
    {
        using var fixture = new IngestFixture();
        var job = Job(fixture);

        Assert.False(IngestPolicies.ShouldAskForManualDownload(job, fixture.Clock.Now()));

        fixture.Queue.RegisterTrigger(job.Id);
        fixture.Queue.RegisterTrigger(job.Id);
        var triggered = fixture.Queue.Get(job.Id)!;
        Assert.False(IngestPolicies.ShouldAskForManualDownload(triggered, fixture.Clock.Now()));

        fixture.Clock.Advance(IngestPolicies.TriggerCooldown + TimeSpan.FromMinutes(1));
        Assert.True(IngestPolicies.ShouldAskForManualDownload(triggered, fixture.Clock.Now()));

        fixture.Queue.SetNeedsManual(job.Id, true);
        Assert.False(IngestPolicies.ShouldAskForManualDownload(fixture.Queue.Get(job.Id)!, fixture.Clock.Now()));
    }

    [Fact]
    public void OnlyRecentReplaysAreImportedWithoutAShareCode()
    {
        var now = new DateTimeOffset(2026, 11, 3, 12, 0, 0, TimeSpan.Zero);

        Assert.True(IngestPolicies.IsRecentEnoughToImport(now - TimeSpan.FromHours(47), now));
        Assert.False(IngestPolicies.IsRecentEnoughToImport(now - TimeSpan.FromHours(49), now));
    }

    [Fact]
    public void PostMatchPollsAreSpreadOverSeveralMinutes()
    {
        Assert.Equal(4, IngestPolicies.PostMatchPollDelays.Length);
        Assert.True(IngestPolicies.PostMatchPollDelays.SequenceEqual(IngestPolicies.PostMatchPollDelays.OrderBy(d => d)));
        Assert.True(IngestPolicies.PostMatchPollDelays[0] < TimeSpan.FromMinutes(1));
    }
}
