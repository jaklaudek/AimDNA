using System.Globalization;
using System.IO.Compression;
using System.Text;
using Microsoft.Data.Sqlite;

namespace AimDNA.Ingest;

public sealed class MatchPlayerRow
{
    public string SteamId { get; set; } = "";
    public string? Name { get; set; }
    public string? Team { get; set; }
    public bool IsLocal { get; set; }
    public int? Kills { get; set; }
    public int? Deaths { get; set; }
    public int? Assists { get; set; }
    public double? Adr { get; set; }
    public double? HsPercent { get; set; }
}

public sealed class MatchRoundRow
{
    public int RoundNo { get; set; }
    public string? WinnerSide { get; set; }
    public string? LocalSide { get; set; }
    public int? StartTick { get; set; }
    public int? EndTick { get; set; }
}

public sealed class MatchEventRow
{
    public int? RoundNo { get; set; }
    public int? Tick { get; set; }
    public string Kind { get; set; } = "";
    public string? ActorSteamId { get; set; }
    public string? TargetSteamId { get; set; }
    public string? Weapon { get; set; }
    public bool? Headshot { get; set; }
    public string? PayloadJson { get; set; }
}

/// <summary>Everything persisted for one match, written in a single transaction.</summary>
public sealed class MatchWrite
{
    /// <summary>Optional <see cref="ReplayTrack"/> JSON (movement + mouse) for the dashboard round replay.</summary>
    public string? ReplayJson { get; set; }

    public long Id { get; set; }
    public ulong? ReservationId { get; set; }
    public uint? TvPort { get; set; }
    public string? ShareCode { get; set; }
    public string MapName { get; set; } = "";
    public string? Mode { get; set; }
    public DateTimeOffset? StartedUtc { get; set; }
    public DateTimeOffset EndedUtc { get; set; }
    public int? ScoreLocal { get; set; }
    public int? ScoreEnemy { get; set; }
    public string? LocalSideStart { get; set; }
    public string? Result { get; set; }
    public string? LocalPlayerName { get; set; }
    public string? LocalSteamId { get; set; }
    public string? DemoSha256 { get; set; }
    public string? InputLogSessionGuid { get; set; }
    public bool HasInputLogs { get; set; }
    public string SyncStatus { get; set; } = SyncStatuses.Ok;
    public string? SyncDetail { get; set; }
    public double? Overall { get; set; }
    public string? Archetype { get; set; }
    public bool Anonymized { get; set; }
    public int SchemaVersion { get; set; } = 1;
    public string? Source { get; set; }

    /// <summary><see cref="MatchSubjects.Owner"/> for the user's own matches, <see cref="MatchSubjects.Other"/> for an uploaded match analysed for someone else.</summary>
    public string Subject { get; set; } = MatchSubjects.Owner;

    public string FeaturesJson { get; set; } = "{}";
    public string SlimJson { get; set; } = "{}";
    public string FeaturesSchemaVersion { get; set; } = "unknown";
    public string? ConfigSchemaVersion { get; set; }
    public string? ProfileJson { get; set; }
    public string? SummaryJson { get; set; }

    public List<MatchPlayerRow> Players { get; } = new();
    public List<MatchRoundRow> Rounds { get; } = new();
    public List<MatchEventRow> Events { get; } = new();
    public Dictionary<string, double> Metrics { get; } = new();
}

public static class SyncStatuses
{
    public const string Ok = "ok";
    public const string SyncFailed = "sync_failed";
    public const string NoLogs = "no_logs";
}

public sealed record MatchSummaryRow(
    long Id,
    string MapName,
    DateTimeOffset EndedUtc,
    int? ScoreLocal,
    int? ScoreEnemy,
    string? Result,
    string? LocalPlayerName,
    string? LocalSteamId,
    bool HasInputLogs,
    string SyncStatus,
    double? Overall,
    string? Archetype,
    bool Anonymized,
    string? ShareCode,
    string UpdatedUtc,
    string Subject = MatchSubjects.Owner,
    string? Source = null,
    string? Mode = null)
{
    public bool IsOwner => Subject != MatchSubjects.Other;
}

public sealed record MatchRowCounts(int Players, int Rounds, int Events, int Metrics, int Documents);

public sealed class MatchStore
{
    private readonly IngestDb _db;

    public MatchStore(IngestDb db)
    {
        _db = db;
    }

    private static string Iso(DateTimeOffset value) => value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseIso(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    public static byte[] Compress(string text)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            gz.Write(Encoding.UTF8.GetBytes(text));
        }

        return ms.ToArray();
    }

    public static string Decompress(byte[] data)
    {
        using var input = new MemoryStream(data);
        using var gz = new GZipStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(gz, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public void SaveMatch(MatchWrite m)
    {
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        var now = Iso(DateTimeOffset.UtcNow);

        // Parent delete + CASCADE normally clears children. Also wipe children by match_id so a re-save
        // never hits UNIQUE on match_features (or leftover rows) if an older connection wrote with FKs off.
        Exec(c, tx, "DELETE FROM matches WHERE id=$id", ("$id", m.Id));
        Exec(c, tx, "DELETE FROM match_features WHERE match_id=$id", ("$id", m.Id));
        Exec(c, tx, "DELETE FROM players WHERE match_id=$id", ("$id", m.Id));
        Exec(c, tx, "DELETE FROM rounds WHERE match_id=$id", ("$id", m.Id));
        Exec(c, tx, "DELETE FROM events WHERE match_id=$id", ("$id", m.Id));
        Exec(c, tx, "DELETE FROM match_documents WHERE match_id=$id", ("$id", m.Id));
        Exec(c, tx, "DELETE FROM metric_values WHERE match_id=$id", ("$id", m.Id));

        Exec(c, tx, """
            INSERT INTO matches (id, reservation_id, tv_port, share_code, map_name, mode, started_utc, ended_utc,
              score_local, score_enemy, local_side_start, result, local_player_name, local_steam_id, demo_sha256,
              input_log_session_guid, has_input_logs, sync_status, sync_detail, overall, archetype, anonymized,
              schema_version, source, subject, created_utc, updated_utc)
            VALUES ($id, $res, $tv, $share, $map, $mode, $started, $ended,
              $sl, $se, $side, $result, $lname, $lsteam, $sha,
              $guid, $logs, $sync, $syncd, $overall, $arch, $anon,
              $schema, $source, $subject, $now, $now)
            """,
            ("$subject", m.Subject == MatchSubjects.Other ? MatchSubjects.Other : MatchSubjects.Owner),
            ("$id", m.Id), ("$res", m.ReservationId is null ? null : (long)m.ReservationId.Value),
            ("$tv", m.TvPort is null ? null : (long)m.TvPort.Value), ("$share", m.ShareCode),
            ("$map", m.MapName), ("$mode", m.Mode),
            ("$started", m.StartedUtc is null ? null : Iso(m.StartedUtc.Value)), ("$ended", Iso(m.EndedUtc)),
            ("$sl", m.ScoreLocal), ("$se", m.ScoreEnemy), ("$side", m.LocalSideStart), ("$result", m.Result),
            ("$lname", m.LocalPlayerName), ("$lsteam", m.LocalSteamId), ("$sha", m.DemoSha256),
            ("$guid", m.InputLogSessionGuid), ("$logs", m.HasInputLogs ? 1 : 0), ("$sync", m.SyncStatus),
            ("$syncd", m.SyncDetail), ("$overall", m.Overall), ("$arch", m.Archetype), ("$anon", m.Anonymized ? 1 : 0),
            ("$schema", m.SchemaVersion), ("$source", m.Source), ("$now", now));

        foreach (var p in m.Players)
        {
            Exec(c, tx, """
                INSERT INTO players (match_id, steam_id, name, team, is_local, kills, deaths, assists, adr, hs_percent)
                VALUES ($m, $s, $n, $t, $l, $k, $d, $a, $adr, $hs)
                """,
                ("$m", m.Id), ("$s", p.SteamId), ("$n", p.Name), ("$t", p.Team), ("$l", p.IsLocal ? 1 : 0),
                ("$k", p.Kills), ("$d", p.Deaths), ("$a", p.Assists), ("$adr", p.Adr), ("$hs", p.HsPercent));
        }

        foreach (var r in m.Rounds)
        {
            Exec(c, tx, """
                INSERT INTO rounds (match_id, round_no, winner_side, local_side, start_tick, end_tick)
                VALUES ($m, $r, $w, $ls, $st, $et)
                """,
                ("$m", m.Id), ("$r", r.RoundNo), ("$w", r.WinnerSide), ("$ls", r.LocalSide),
                ("$st", r.StartTick), ("$et", r.EndTick));
        }

        foreach (var e in m.Events)
        {
            Exec(c, tx, """
                INSERT INTO events (match_id, round_no, tick, kind, actor_steam_id, target_steam_id, weapon, headshot, payload_json)
                VALUES ($m, $r, $t, $k, $a, $tg, $w, $h, $p)
                """,
                ("$m", m.Id), ("$r", e.RoundNo), ("$t", e.Tick), ("$k", e.Kind), ("$a", e.ActorSteamId),
                ("$tg", e.TargetSteamId), ("$w", e.Weapon), ("$h", e.Headshot is null ? null : e.Headshot.Value ? 1 : 0),
                ("$p", e.PayloadJson));
        }

        Exec(c, tx, """
            INSERT INTO match_features (match_id, features_schema_version, config_schema_version, profile_json, summary_json)
            VALUES ($m, $v, $cv, $p, $s)
            """,
            ("$m", m.Id), ("$v", m.FeaturesSchemaVersion), ("$cv", m.ConfigSchemaVersion),
            ("$p", m.ProfileJson), ("$s", m.SummaryJson));

        InsertDocument(c, tx, m.Id, "features", m.FeaturesJson);
        InsertDocument(c, tx, m.Id, "demo_slim", m.SlimJson);
        if (!string.IsNullOrEmpty(m.ReplayJson))
        {
            InsertDocument(c, tx, m.Id, ReplayTrack.DocumentKind, m.ReplayJson);
        }

        foreach (var (metric, value) in m.Metrics)
        {
            if (double.IsFinite(value))
            {
                Exec(c, tx, "INSERT OR REPLACE INTO metric_values (match_id, metric, value) VALUES ($m, $k, $v)",
                    ("$m", m.Id), ("$k", metric), ("$v", value));
            }
        }

        tx.Commit();
    }

    private static void InsertDocument(SqliteConnection c, SqliteTransaction tx, long matchId, string kind, string json)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT OR REPLACE INTO match_documents (match_id, kind, encoding, data) VALUES ($m, $k, 'gzip', $d)";
        cmd.Parameters.AddWithValue("$m", matchId);
        cmd.Parameters.AddWithValue("$k", kind);
        cmd.Parameters.AddWithValue("$d", Compress(json));
        cmd.ExecuteNonQuery();
    }

    public MatchRowCounts CountRows(long matchId)
    {
        using var c = _db.Open();
        int Count(string table) => Convert.ToInt32(Scalar(c, $"SELECT COUNT(*) FROM {table} WHERE match_id=$m", ("$m", matchId)), CultureInfo.InvariantCulture);
        return new MatchRowCounts(Count("players"), Count("rounds"), Count("events"), Count("metric_values"), Count("match_documents"));
    }

    public bool Exists(long matchId)
    {
        using var c = _db.Open();
        return Scalar(c, "SELECT 1 FROM matches WHERE id=$m", ("$m", matchId)) is not null;
    }

    public bool ExistsByDemoSha(string sha256)
    {
        using var c = _db.Open();
        return Scalar(c, "SELECT 1 FROM matches WHERE demo_sha256=$s", ("$s", sha256)) is not null;
    }

    private string SummaryColumns =>
        "id, map_name, ended_utc, score_local, score_enemy, result, local_player_name, local_steam_id, " +
        "has_input_logs, sync_status, overall, archetype, anonymized, share_code, updated_utc, " +
        (_db.HasCurrentSchema() ? "subject" : "'owner' AS subject") + ", source, mode";

    public IReadOnlyList<MatchSummaryRow> ListMatches()
    {
        using var c = _db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT {SummaryColumns} FROM matches ORDER BY ended_utc DESC";
        using var r = cmd.ExecuteReader();
        var list = new List<MatchSummaryRow>();
        while (r.Read())
        {
            list.Add(ReadSummary(r));
        }

        return list;
    }

    public MatchSummaryRow? GetMatch(long id)
    {
        using var c = _db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT {SummaryColumns} FROM matches WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadSummary(r) : null;
    }

    /// <summary>Cheap change token for caches: changes whenever any match is added, updated or removed.</summary>
    public string ChangeToken()
    {
        using var c = _db.Open();
        var v = Scalar(c, "SELECT COUNT(*) || '|' || IFNULL(MAX(updated_utc), '') FROM matches");
        return Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";
    }

    public string? GetDocument(long matchId, string kind)
    {
        using var c = _db.Open();
        var data = Scalar(c, "SELECT data FROM match_documents WHERE match_id=$m AND kind=$k", ("$m", matchId), ("$k", kind));
        return data is byte[] bytes ? Decompress(bytes) : null;
    }

    public IReadOnlyList<(string Metric, double Value)> GetMetrics(long matchId)
    {
        using var c = _db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT metric, value FROM metric_values WHERE match_id=$m ORDER BY metric";
        cmd.Parameters.AddWithValue("$m", matchId);
        using var r = cmd.ExecuteReader();
        var list = new List<(string, double)>();
        while (r.Read())
        {
            list.Add((r.GetString(0), r.GetDouble(1)));
        }

        return list;
    }

    /// <summary>
    /// Metric history for trend charts, oldest first. By default only the user's own matches count, so analyses of
    /// other players' uploaded demos never leak into the user's profile.
    /// </summary>
    public IReadOnlyList<(DateTimeOffset EndedUtc, double Value)> GetMetricHistory(string metric, bool ownerOnly = true)
    {
        using var c = _db.Open();
        using var cmd = c.CreateCommand();
        var filter = ownerOnly && _db.HasCurrentSchema() ? $"AND m.subject <> '{MatchSubjects.Other}'" : "";
        cmd.CommandText = $"""
            SELECT m.ended_utc, v.value FROM metric_values v JOIN matches m ON m.id = v.match_id
            WHERE v.metric=$k {filter} ORDER BY m.ended_utc
            """;
        cmd.Parameters.AddWithValue("$k", metric);
        using var r = cmd.ExecuteReader();
        var list = new List<(DateTimeOffset, double)>();
        while (r.Read())
        {
            list.Add((ParseIso(r.GetString(0)), r.GetDouble(1)));
        }

        return list;
    }

    public void DeleteMatch(long id)
    {
        using var c = _db.Open();
        Exec(c, null, "DELETE FROM matches WHERE id=$id", ("$id", id));
    }

    public string? GetChain(string steamId)
    {
        using var c = _db.Open();
        return Scalar(c, "SELECT last_code FROM share_code_chain WHERE steam_id=$s", ("$s", steamId)) as string;
    }

    public void DeleteChain(string steamId)
    {
        using var c = _db.Open();
        Exec(c, null, "DELETE FROM share_code_chain WHERE steam_id=$s", ("$s", steamId));
    }

    public void SetChain(string steamId, string lastCode)
    {
        using var c = _db.Open();
        Exec(c, null, """
            INSERT INTO share_code_chain (steam_id, last_code, updated_utc) VALUES ($s, $c, $u)
            ON CONFLICT(steam_id) DO UPDATE SET last_code=excluded.last_code, updated_utc=excluded.updated_utc
            """,
            ("$s", steamId), ("$c", lastCode), ("$u", Iso(DateTimeOffset.UtcNow)));
    }

    public void UpsertSession(string guid, DateTimeOffset? start, DateTimeOffset? end, string? mousePath, string? keyboardPath)
    {
        using var c = _db.Open();
        Exec(c, null, """
            INSERT INTO sessions (guid, started_utc, ended_utc, mouse_path, keyboard_path)
            VALUES ($g, $s, $e, $m, $k)
            ON CONFLICT(guid) DO UPDATE SET started_utc=excluded.started_utc, ended_utc=excluded.ended_utc,
              mouse_path=excluded.mouse_path, keyboard_path=excluded.keyboard_path
            """,
            ("$g", guid), ("$s", start is null ? null : Iso(start.Value)), ("$e", end is null ? null : Iso(end.Value)),
            ("$m", mousePath), ("$k", keyboardPath));
    }

    public void MarkSessionIngested(string guid, long matchId, DateTimeOffset deleteAfterUtc)
    {
        using var c = _db.Open();
        Exec(c, null,
            "UPDATE sessions SET ingested=1, match_id=$m, delete_after_utc=$d WHERE guid=$g",
            ("$g", guid), ("$m", matchId), ("$d", Iso(deleteAfterUtc)));
    }

    public IReadOnlyList<(string Guid, string? MousePath, string? KeyboardPath)> SessionsDueForDeletion(DateTimeOffset now)
    {
        using var c = _db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT guid, mouse_path, keyboard_path FROM sessions WHERE ingested=1 AND delete_after_utc IS NOT NULL AND delete_after_utc <= $n";
        cmd.Parameters.AddWithValue("$n", Iso(now));
        using var r = cmd.ExecuteReader();
        var list = new List<(string, string?, string?)>();
        while (r.Read())
        {
            list.Add((r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2)));
        }

        return list;
    }

    public void ForgetSessionFiles(string guid)
    {
        using var c = _db.Open();
        Exec(c, null, "UPDATE sessions SET mouse_path=NULL, keyboard_path=NULL, delete_after_utc=NULL WHERE guid=$g", ("$g", guid));
    }

    private static MatchSummaryRow ReadSummary(SqliteDataReader r) => new(
        r.GetInt64(0),
        r.GetString(1),
        ParseIso(r.GetString(2)),
        r.IsDBNull(3) ? null : r.GetInt32(3),
        r.IsDBNull(4) ? null : r.GetInt32(4),
        r.IsDBNull(5) ? null : r.GetString(5),
        r.IsDBNull(6) ? null : r.GetString(6),
        r.IsDBNull(7) ? null : r.GetString(7),
        r.GetInt32(8) != 0,
        r.GetString(9),
        r.IsDBNull(10) ? null : r.GetDouble(10),
        r.IsDBNull(11) ? null : r.GetString(11),
        r.GetInt32(12) != 0,
        r.IsDBNull(13) ? null : r.GetString(13),
        r.GetString(14),
        r.IsDBNull(15) ? MatchSubjects.Owner : r.GetString(15),
        r.IsDBNull(16) ? null : r.GetString(16),
        r.FieldCount > 17 && !r.IsDBNull(17) ? r.GetString(17) : null);

    internal static object? Scalar(SqliteConnection c, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args)
        {
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        var result = cmd.ExecuteScalar();
        return result is DBNull ? null : result;
    }

    internal static void Exec(SqliteConnection c, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in args)
        {
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        cmd.ExecuteNonQuery();
    }
}
