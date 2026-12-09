namespace AimDNA.Ingest;

/// <summary>Pure decision rules used by the tray coordinator (kept here so they can be unit-tested).</summary>
public static class IngestPolicies
{
    public const int MaxCs2Triggers = 2;
    public static readonly TimeSpan TriggerCooldown = TimeSpan.FromMinutes(12);
    public static readonly TimeSpan MaxDemoAge = TimeSpan.FromDays(30);

    /// <summary>The heavy worker (Go parser + features) may start now.</summary>
    /// <param name="pendingJob">When set and the job is a hand-uploaded demo, the worker may run even if CS2 is open
    /// (parsing a file does not require closing the game). Other jobs still follow <paramref name="settings"/>.</param>
    public static bool CanStartWorker(IngestSettings settings, bool cs2Running, bool inMatch, IngestJob? pendingJob = null) =>
        (pendingJob is { Source: JobSources.Manual } ||
         (settings.Mode != IngestMode.Off && !(settings.HeavyStepsOnlyWhenCs2Closed && (cs2Running || inMatch))));

    /// <summary>
    /// Whether to ask the running CS2 client to download this job's demo now. Never launches the game itself,
    /// never interrupts a match, and only does so for the newest waiting job a few times.
    /// </summary>
    public static bool ShouldTriggerCs2Download(
        IngestJob job,
        IngestJob newestPending,
        IngestSettings settings,
        DateTimeOffset now,
        bool cs2Running,
        bool inMatch)
    {
        if (settings.Mode == IngestMode.Off || !settings.AutoDownloadViaCs2 || !cs2Running || inMatch)
        {
            return false;
        }

        if (job.State != JobStates.DemoPending || !job.Approved || string.IsNullOrEmpty(job.ShareCode))
        {
            return false;
        }

        if (job.Id != newestPending.Id || job.TriggerCount >= MaxCs2Triggers)
        {
            return false;
        }

        return job.LastTriggerUtc is null || now - job.LastTriggerUtc >= TriggerCooldown;
    }

    /// <summary>After the automatic attempts fail the user is asked to download the demo manually.</summary>
    public static bool ShouldAskForManualDownload(IngestJob job, DateTimeOffset now) =>
        job is { State: JobStates.DemoPending, Approved: true, NeedsManual: false } &&
        job.TriggerCount >= MaxCs2Triggers &&
        job.LastTriggerUtc is { } last &&
        now - last >= TriggerCooldown;

    /// <summary>Replays that appear without a known share code are imported only when they are recent.</summary>
    public static bool IsRecentEnoughToImport(DateTimeOffset demoWriteUtc, DateTimeOffset now) =>
        now - demoWriteUtc <= TimeSpan.FromHours(48);

    /// <summary>Delay before each extra poll after the game reports the end of a match (Valve's API lags).</summary>
    public static readonly TimeSpan[] PostMatchPollDelays =
    [
        TimeSpan.FromSeconds(20), TimeSpan.FromMinutes(1.5), TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(10)
    ];
}
