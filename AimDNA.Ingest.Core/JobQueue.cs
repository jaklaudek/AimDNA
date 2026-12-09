using System.Globalization;
using Microsoft.Data.Sqlite;

namespace AimDNA.Ingest;

public static class JobStates
{
    /// <summary>Share code known, waiting for the user's click (notification mode).</summary>
    public const string Discovered = "discovered";

    /// <summary>Approved; waiting for the demo to appear in the replays folder / to be downloadable.</summary>
    public const string DemoPending = "demo_pending";

    public const string Downloading = "downloading";

    /// <summary>The .dem file is on disk and complete; waiting for the worker.</summary>
    public const string Downloaded = "downloaded";

    public const string Processing = "processing";

    /// <summary>Uploaded demo parsed; the user must pick which player to analyse.</summary>
    public const string AwaitingPlayer = "awaiting_player";

    /// <summary>Stored in SQLite; cleanup of demo/intermediate files still pending.</summary>
    public const string Stored = "stored";

    public const string Cleaned = "cleaned";
    public const string Failed = "failed";
    public const string Expired = "expired";
    public const string Cancelled = "cancelled";

    public static bool IsTerminal(string state) => state is Cleaned or Failed or Expired or Cancelled;
}

public sealed record IngestJob(
    long Id,
    long? MatchId,
    string? ShareCode,
    ulong? ReservationId,
    ushort? Token,
    string State,
    string? Step,
    bool Approved,
    bool Notified,
    bool NeedsManual,
    int Attempts,
    DateTimeOffset? NextTryUtc,
    string? LastError,
    string? DemoPath,
    string? DemoUrl,
    string? InfoPath,
    int TriggerCount,
    DateTimeOffset? LastTriggerUtc,
    DateTimeOffset? MatchTimeUtc,
    string? Source,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc,
    string? PayloadJson = null)
{
    public bool IsManual => Source == JobSources.Manual;

    public ManualJobPayload? Manual => IsManual ? ManualJobPayload.FromJson(PayloadJson) : null;
}

/// <summary>Persistent, restart-safe job queue (state machine stored in the <c>jobs</c> table).</summary>
public sealed class JobQueue
{
    public const int MaxAttempts = 6;

    private static readonly TimeSpan[] BackoffSchedule =
    [
        TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15),
        TimeSpan.FromMinutes(60), TimeSpan.FromHours(3), TimeSpan.FromHours(6)
    ];

    private const string BaseColumns =
        "id, match_id, share_code, reservation_id, token, state, step, approved, notified, needs_manual, attempts, " +
        "next_try_utc, last_error, demo_path, demo_url, info_path, trigger_count, last_trigger_utc, match_time_utc, " +
        "source, created_utc, updated_utc, ";

    private string Columns => BaseColumns + (_db.HasCurrentSchema() ? "payload_json" : "NULL AS payload_json");

    private readonly IngestDb _db;
    private readonly Func<DateTimeOffset> _clock;

    public JobQueue(IngestDb db, Func<DateTimeOffset>? clock = null)
    {
        _db = db;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public static TimeSpan Backoff(int attempts) =>
        BackoffSchedule[Math.Clamp(attempts - 1, 0, BackoffSchedule.Length - 1)];

    private static string Iso(DateTimeOffset value) => value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset? ParseIso(object value) =>
        value is string s
            ? DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal)
            : null;

    /// <summary>Creates a job for a share code, or returns the existing one (idempotent per match id).</summary>
    public (IngestJob Job, bool Created) EnqueueShareCode(string shareCode, bool approved, string source)
    {
        var data = ShareCode.Decode(shareCode);
        var canonical = ShareCode.Encode(data);
        var existing = GetByMatchId((long)data.MatchId);
        if (existing is not null)
        {
            return (existing, false);
        }

        var now = _clock();
        using var c = _db.Open();
        MatchStore.Exec(c, null, """
            INSERT INTO jobs (match_id, share_code, reservation_id, token, state, approved, source, created_utc, updated_utc)
            VALUES ($m, $s, $r, $t, $st, $a, $src, $now, $now)
            """,
            ("$m", (long)data.MatchId), ("$s", canonical), ("$r", (long)data.ReservationId), ("$t", (int)data.Token),
            ("$st", approved ? JobStates.DemoPending : JobStates.Discovered), ("$a", approved ? 1 : 0),
            ("$src", source), ("$now", Iso(now)));
        return (GetByMatchId((long)data.MatchId)!, true);
    }

    /// <summary>Job for a demo that appeared in the replays folder without a known share code.</summary>
    public (IngestJob Job, bool Created) EnqueueReplay(DemoInfo? info, ReplayFileName name, string demoPath, string? infoPath, bool approved)
    {
        var matchId = info is { MatchId: > 0 } ? (long)info.MatchId : (long?)null;
        if (matchId is not null && GetByMatchId(matchId.Value) is { } existing)
        {
            return (existing, false);
        }

        var now = _clock();
        using var c = _db.Open();
        MatchStore.Exec(c, null, """
            INSERT INTO jobs (match_id, reservation_id, state, approved, demo_path, info_path, match_time_utc, source, created_utc, updated_utc)
            VALUES ($m, $r, $st, $a, $d, $i, $mt, 'replays', $now, $now)
            """,
            ("$m", matchId), ("$r", (long)name.ReservationId),
            ("$st", approved ? JobStates.Downloaded : JobStates.Discovered), ("$a", approved ? 1 : 0),
            ("$d", demoPath), ("$i", infoPath),
            ("$mt", info?.MatchTimeUtc is { } t ? Iso(t) : null), ("$now", Iso(now)));
        var id = Convert.ToInt64(MatchStore.Scalar(c, "SELECT last_insert_rowid()"), CultureInfo.InvariantCulture);
        return (Get(id)!, true);
    }

    /// <summary>
    /// Job for a demo uploaded on the match list page. It is approved and claimable at once: the first worker run unpacks and
    /// parses the demo and lists its players, the second (after the user picked one) analyses and stores the match.
    /// </summary>
    public IngestJob EnqueueManual(string demoPath, ManualJobPayload payload)
    {
        var now = _clock();
        using var c = _db.Open();
        MatchStore.Exec(c, null, """
            INSERT INTO jobs (state, step, approved, demo_path, match_time_utc, source, payload_json, created_utc, updated_utc)
            VALUES ($st, 'uploaded', 1, $d, $mt, $src, $p, $now, $now)
            """,
            ("$st", JobStates.Downloaded), ("$d", demoPath),
            ("$mt", payload.FileTimeUtc is { } t ? Iso(t) : null),
            ("$src", JobSources.Manual), ("$p", payload.ToJson()), ("$now", Iso(now)));
        var id = Convert.ToInt64(MatchStore.Scalar(c, "SELECT last_insert_rowid()"), CultureInfo.InvariantCulture);
        return Get(id)!;
    }

    public void SetDemoPath(long id, string demoPath) => Update(id, "demo_path=$d", ("$d", demoPath));

    public void SetPayload(long id, ManualJobPayload payload) => Update(id, "payload_json=$p", ("$p", payload.ToJson()));

    /// <summary>Players are known; the worker stops until the user chooses one on the match list page.</summary>
    public void AwaitPlayer(long id, ManualJobPayload payload) =>
        Update(id, "state=$s, step='choose', payload_json=$p, last_error=NULL",
            ("$s", JobStates.AwaitingPlayer), ("$p", payload.ToJson()));

    /// <summary>Stores the chosen player (one of those found in the demo) and makes the job claimable again.</summary>
    public bool SelectPlayer(long id, string steamId)
    {
        var job = Get(id);
        if (job is not { State: JobStates.AwaitingPlayer } || job.Manual is not { } payload)
        {
            return false;
        }

        var player = payload.Players.FirstOrDefault(p => p.SteamId == steamId);
        if (player is null)
        {
            return false;
        }

        payload.SelectedSteamId = player.SteamId;
        payload.SelectedName = player.Name;
        using var c = _db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            UPDATE jobs SET state=$downloaded, step='selected', payload_json=$p, attempts=0, next_try_utc=NULL,
              last_error=NULL, updated_utc=$now
            WHERE id=$id AND state=$awaiting
            """;
        cmd.Parameters.AddWithValue("$downloaded", JobStates.Downloaded);
        cmd.Parameters.AddWithValue("$awaiting", JobStates.AwaitingPlayer);
        cmd.Parameters.AddWithValue("$p", payload.ToJson());
        cmd.Parameters.AddWithValue("$now", Iso(_clock()));
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }

    /// <summary>Links a manual job to the match it produced; an older job pointing at the same match lets go of it.</summary>
    public void SetMatchId(long id, long matchId)
    {
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        MatchStore.Exec(c, tx, "UPDATE jobs SET match_id=NULL WHERE match_id=$m AND id<>$id", ("$m", matchId), ("$id", id));
        MatchStore.Exec(c, tx, "UPDATE jobs SET match_id=$m, updated_utc=$now WHERE id=$id",
            ("$m", matchId), ("$now", Iso(_clock())), ("$id", id));
        tx.Commit();
    }

    public IngestJob? Get(long id)
    {
        using var c = _db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM jobs WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader();
        return r.Read() ? Read(r) : null;
    }

    public IngestJob? GetByMatchId(long matchId)
    {
        using var c = _db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM jobs WHERE match_id=$m";
        cmd.Parameters.AddWithValue("$m", matchId);
        using var r = cmd.ExecuteReader();
        return r.Read() ? Read(r) : null;
    }

    public IReadOnlyList<IngestJob> List(bool includeTerminal = true)
    {
        using var c = _db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM jobs ORDER BY id DESC";
        using var r = cmd.ExecuteReader();
        var list = new List<IngestJob>();
        while (r.Read())
        {
            var job = Read(r);
            if (includeTerminal || !JobStates.IsTerminal(job.State))
            {
                list.Add(job);
            }
        }

        return list;
    }

    public IReadOnlyList<IngestJob> InState(string state) =>
        List().Where(j => j.State == state).OrderBy(j => j.Id).ToList();

    public void Approve(long id)
    {
        Update(id, "approved=1, state=CASE WHEN state=$discovered THEN CASE WHEN demo_path IS NOT NULL THEN $downloaded ELSE $pending END ELSE state END",
            ("$discovered", JobStates.Discovered), ("$downloaded", JobStates.Downloaded), ("$pending", JobStates.DemoPending));
    }

    public int ApproveAllDiscovered()
    {
        var jobs = InState(JobStates.Discovered);
        foreach (var job in jobs)
        {
            Approve(job.Id);
        }

        return jobs.Count;
    }

    public void MarkNotified(long id) => Update(id, "notified=1");

    public void SetNeedsManual(long id, bool value) => Update(id, "needs_manual=$v", ("$v", value ? 1 : 0));

    public void SetDemoUrl(long id, string? url, DateTimeOffset? matchTime = null) =>
        Update(id, "demo_url=COALESCE($u, demo_url), match_time_utc=COALESCE($mt, match_time_utc)",
            ("$u", url), ("$mt", matchTime is null ? null : Iso(matchTime.Value)));

    public void RegisterTrigger(long id)
    {
        Update(id, "trigger_count=trigger_count+1, last_trigger_utc=$now", ("$now", Iso(_clock())));
    }

    public void BeginDownload(long id) => Update(id, "state=$s, step='download'", ("$s", JobStates.Downloading));

    /// <summary>Demo is complete on disk; job becomes claimable by the worker.</summary>
    public void AttachDemo(long id, string demoPath, string? infoPath, DateTimeOffset? matchTime = null)
    {
        Update(id,
            "demo_path=$d, info_path=COALESCE($i, info_path), match_time_utc=COALESCE($mt, match_time_utc), " +
            "state=CASE WHEN approved=1 THEN $downloaded ELSE state END, needs_manual=0, last_error=NULL",
            ("$d", demoPath), ("$i", infoPath), ("$mt", matchTime is null ? null : Iso(matchTime.Value)),
            ("$downloaded", JobStates.Downloaded));
    }

    /// <summary>Next approved job in <c>downloaded</c> state that is due and would be claimed by <see cref="ClaimForProcessing"/>, without taking it.</summary>
    public IngestJob? PeekNextApprovedDownloaded(string? onlySource = null)
    {
        var now = Iso(_clock());
        using var c = _db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT id FROM jobs WHERE state=$s AND approved=1 AND (next_try_utc IS NULL OR next_try_utc <= $now)
              AND ($src IS NULL OR source=$src)
            ORDER BY id LIMIT 1
            """;
        cmd.Parameters.AddWithValue("$s", JobStates.Downloaded);
        cmd.Parameters.AddWithValue("$now", now);
        cmd.Parameters.AddWithValue("$src", (object?)onlySource ?? DBNull.Value);
        var id = cmd.ExecuteScalar() is long l ? l : (long?)null;
        return id is { } i ? Get(i) : null;
    }

    /// <summary>Atomically takes the next approved, due job in <c>downloaded</c> state (optionally only from one source).</summary>
    public IngestJob? ClaimForProcessing(string? onlySource = null)
    {
        var now = Iso(_clock());
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        long? id;
        using (var cmd = c.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                SELECT id FROM jobs WHERE state=$s AND approved=1 AND (next_try_utc IS NULL OR next_try_utc <= $now)
                  AND ($src IS NULL OR source=$src)
                ORDER BY id LIMIT 1
                """;
            cmd.Parameters.AddWithValue("$s", JobStates.Downloaded);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$src", (object?)onlySource ?? DBNull.Value);
            id = cmd.ExecuteScalar() is long l ? l : null;
        }

        if (id is null)
        {
            return null;
        }

        MatchStore.Exec(c, tx, "UPDATE jobs SET state=$s, step='start', updated_utc=$now WHERE id=$id",
            ("$s", JobStates.Processing), ("$now", now), ("$id", id.Value));
        tx.Commit();
        return Get(id.Value);
    }

    public void SetStep(long id, string step) => Update(id, "step=$step", ("$step", step));

    public void MarkStored(long id) => Update(id, "state=$s, step='stored', last_error=NULL", ("$s", JobStates.Stored));

    public void MarkCleaned(long id) => Update(id, "state=$s, step='done'", ("$s", JobStates.Cleaned));

    public void Cancel(long id) => Update(id, "state=$s", ("$s", JobStates.Cancelled));

    /// <summary>
    /// User declined the match (or dismissed a failed one). Only jobs nobody is working on can be dropped:
    /// a running download or worker is left alone.
    /// </summary>
    public bool TryReject(long id)
    {
        var now = Iso(_clock());
        using var c = _db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            UPDATE jobs SET state=$cancelled, updated_utc=$now
            WHERE id=$id AND state IN ($discovered, $pending, $downloaded, $failed, $expired, $awaiting)
            """;
        cmd.Parameters.AddWithValue("$awaiting", JobStates.AwaitingPlayer);
        cmd.Parameters.AddWithValue("$cancelled", JobStates.Cancelled);
        cmd.Parameters.AddWithValue("$discovered", JobStates.Discovered);
        cmd.Parameters.AddWithValue("$pending", JobStates.DemoPending);
        cmd.Parameters.AddWithValue("$downloaded", JobStates.Downloaded);
        cmd.Parameters.AddWithValue("$failed", JobStates.Failed);
        cmd.Parameters.AddWithValue("$expired", JobStates.Expired);
        cmd.Parameters.AddWithValue("$now", now);
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }

    public void MarkExpired(long id, string reason) =>
        Update(id, "state=$s, last_error=$e", ("$s", JobStates.Expired), ("$e", reason));

    /// <summary>
    /// Records a failed attempt. Below <see cref="MaxAttempts"/> the job goes back to <paramref name="retryState"/>
    /// with an exponential back-off; afterwards it becomes <c>failed</c>.
    /// </summary>
    public IngestJob Fail(long id, string error, string retryState)
    {
        var job = Get(id) ?? throw new InvalidOperationException($"Job {id} not found.");
        var attempts = job.Attempts + 1;
        var now = _clock();
        if (attempts >= MaxAttempts)
        {
            Update(id, "state=$s, attempts=$a, last_error=$e, next_try_utc=NULL",
                ("$s", JobStates.Failed), ("$a", attempts), ("$e", Trim(error)));
        }
        else
        {
            Update(id, "state=$s, attempts=$a, last_error=$e, next_try_utc=$n",
                ("$s", retryState), ("$a", attempts), ("$e", Trim(error)), ("$n", Iso(now + Backoff(attempts))));
        }

        return Get(id)!;
    }

    /// <summary>Manual retry: back to the stage that matches what is already on disk.</summary>
    public void Retry(long id)
    {
        var job = Get(id) ?? throw new InvalidOperationException($"Job {id} not found.");
        var state = job.DemoPath is not null && File.Exists(job.DemoPath) ? JobStates.Downloaded : JobStates.DemoPending;
        Update(id, "state=$s, attempts=0, next_try_utc=NULL, last_error=NULL, approved=1",
            ("$s", state));
    }

    /// <summary>After a crash: jobs left mid-flight return to the stage before them.</summary>
    public int RecoverInterrupted()
    {
        using var c = _db.Open();
        var now = Iso(_clock());
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            UPDATE jobs SET
              state = CASE WHEN state=$processing THEN $downloaded ELSE $pending END,
              updated_utc = $now
            WHERE state IN ($processing, $downloading)
            """;
        cmd.Parameters.AddWithValue("$processing", JobStates.Processing);
        cmd.Parameters.AddWithValue("$downloading", JobStates.Downloading);
        cmd.Parameters.AddWithValue("$downloaded", JobStates.Downloaded);
        cmd.Parameters.AddWithValue("$pending", JobStates.DemoPending);
        cmd.Parameters.AddWithValue("$now", now);
        return cmd.ExecuteNonQuery();
    }

    /// <summary>Valve removes demos about a month after the match; stop waiting for ones that are older.</summary>
    public int ExpireStale(TimeSpan maxAge)
    {
        var cutoff = _clock() - maxAge;
        var count = 0;
        foreach (var job in List(includeTerminal: false))
        {
            if (job.State is JobStates.Discovered or JobStates.DemoPending && job.CreatedUtc < cutoff)
            {
                MarkExpired(job.Id, "Demo niedostępne (starsze niż ~30 dni).");
                count++;
            }
        }

        return count;
    }

    private void Update(long id, string setClause, params (string Name, object? Value)[] args)
    {
        using var c = _db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"UPDATE jobs SET {setClause}, updated_utc=$__now WHERE id=$__id";
        foreach (var (name, value) in args)
        {
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        cmd.Parameters.AddWithValue("$__now", Iso(_clock()));
        cmd.Parameters.AddWithValue("$__id", id);
        cmd.ExecuteNonQuery();
    }

    private static string Trim(string error) => error.Length <= 1000 ? error : error[..1000];

    private static IngestJob Read(SqliteDataReader r)
    {
        object V(int i) => r.GetValue(i);
        bool IsNull(int i) => r.IsDBNull(i);
        return new IngestJob(
            r.GetInt64(0),
            IsNull(1) ? null : r.GetInt64(1),
            IsNull(2) ? null : r.GetString(2),
            IsNull(3) ? null : (ulong)r.GetInt64(3),
            IsNull(4) ? null : (ushort)r.GetInt32(4),
            r.GetString(5),
            IsNull(6) ? null : r.GetString(6),
            r.GetInt32(7) != 0,
            r.GetInt32(8) != 0,
            r.GetInt32(9) != 0,
            r.GetInt32(10),
            IsNull(11) ? null : ParseIso(V(11)),
            IsNull(12) ? null : r.GetString(12),
            IsNull(13) ? null : r.GetString(13),
            IsNull(14) ? null : r.GetString(14),
            IsNull(15) ? null : r.GetString(15),
            r.GetInt32(16),
            IsNull(17) ? null : ParseIso(V(17)),
            IsNull(18) ? null : ParseIso(V(18)),
            IsNull(19) ? null : r.GetString(19),
            ParseIso(V(20))!.Value,
            ParseIso(V(21))!.Value,
            IsNull(22) ? null : r.GetString(22));
    }
}
