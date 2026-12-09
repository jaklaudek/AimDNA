using Microsoft.Data.Sqlite;

namespace AimDNA.Ingest;

/// <summary>SQLite file wrapper: connection factory plus <c>PRAGMA user_version</c> based migrations.</summary>
public sealed class IngestDb
{
    public const int CurrentSchemaVersion = 2;

    private readonly string _connectionString;

    public string Path { get; }

    public bool ReadOnly { get; }

    private IngestDb(string path, bool readOnly)
    {
        Path = path;
        ReadOnly = readOnly;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            Pooling = true
        }.ToString();
    }

    /// <summary>Opens (creating and migrating when needed) the writable database.</summary>
    public static IngestDb OpenReadWrite(string path)
    {
        var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var db = new IngestDb(path, readOnly: false);
        db.Migrate();
        return db;
    }

    /// <summary>Read-only view for the dashboard; null when the file does not exist yet.</summary>
    public static IngestDb? OpenReadOnly(string path) =>
        File.Exists(path) ? new IngestDb(path, readOnly: true) : null;

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    private volatile bool _knownCurrent;

    /// <summary>
    /// The read-only dashboard may open a file that the logger has not migrated yet; queries then fall back to the
    /// columns of schema 1. Once the current schema is seen it is remembered (schemas only grow).
    /// </summary>
    public bool HasCurrentSchema()
    {
        if (_knownCurrent)
        {
            return true;
        }

        _knownCurrent = UserVersion() >= CurrentSchemaVersion;
        return _knownCurrent;
    }

    public int UserVersion()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA user_version";
        return Convert.ToInt32(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private void Migrate()
    {
        using var c = Open();
        using (var wal = c.CreateCommand())
        {
            wal.CommandText = "PRAGMA journal_mode=WAL;";
            wal.ExecuteNonQuery();
        }

        var version = UserVersion();
        foreach (var (target, sql) in Migrations)
        {
            if (version >= target)
            {
                continue;
            }

            using var tx = c.BeginTransaction();
            using (var cmd = c.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }

            using (var setVersion = c.CreateCommand())
            {
                setVersion.Transaction = tx;
                setVersion.CommandText = $"PRAGMA user_version = {target}";
                setVersion.ExecuteNonQuery();
            }

            tx.Commit();
            version = target;
        }
    }

    private static readonly (int Version, string Sql)[] Migrations =
    [
        (1, """
            CREATE TABLE matches (
              id                     INTEGER PRIMARY KEY,
              reservation_id         INTEGER,
              tv_port                INTEGER,
              share_code             TEXT,
              map_name               TEXT NOT NULL,
              mode                   TEXT,
              started_utc            TEXT,
              ended_utc              TEXT NOT NULL,
              score_local            INTEGER,
              score_enemy            INTEGER,
              local_side_start       TEXT,
              result                 TEXT,
              local_player_name      TEXT,
              local_steam_id         TEXT,
              demo_sha256            TEXT,
              input_log_session_guid TEXT,
              has_input_logs         INTEGER NOT NULL DEFAULT 0,
              sync_status            TEXT NOT NULL,
              sync_detail            TEXT,
              overall                REAL,
              archetype              TEXT,
              anonymized             INTEGER NOT NULL DEFAULT 0,
              schema_version         INTEGER NOT NULL,
              source                 TEXT,
              created_utc            TEXT NOT NULL,
              updated_utc            TEXT NOT NULL
            );
            CREATE INDEX ix_matches_ended ON matches(ended_utc DESC);

            CREATE TABLE players (
              match_id  INTEGER NOT NULL REFERENCES matches(id) ON DELETE CASCADE,
              steam_id  TEXT NOT NULL,
              name      TEXT,
              team      TEXT,
              is_local  INTEGER NOT NULL DEFAULT 0,
              kills     INTEGER,
              deaths    INTEGER,
              assists   INTEGER,
              adr       REAL,
              hs_percent REAL,
              PRIMARY KEY (match_id, steam_id)
            );

            CREATE TABLE rounds (
              match_id     INTEGER NOT NULL REFERENCES matches(id) ON DELETE CASCADE,
              round_no     INTEGER NOT NULL,
              winner_side  TEXT,
              local_side   TEXT,
              start_tick   INTEGER,
              end_tick     INTEGER,
              PRIMARY KEY (match_id, round_no)
            );

            CREATE TABLE events (
              id             INTEGER PRIMARY KEY AUTOINCREMENT,
              match_id       INTEGER NOT NULL REFERENCES matches(id) ON DELETE CASCADE,
              round_no       INTEGER,
              tick           INTEGER,
              kind           TEXT NOT NULL,
              actor_steam_id TEXT,
              target_steam_id TEXT,
              weapon         TEXT,
              headshot       INTEGER,
              payload_json   TEXT
            );
            CREATE INDEX ix_events_match ON events(match_id, kind, round_no);

            CREATE TABLE match_features (
              match_id                INTEGER PRIMARY KEY REFERENCES matches(id) ON DELETE CASCADE,
              features_schema_version TEXT NOT NULL,
              config_schema_version   TEXT,
              profile_json            TEXT,
              summary_json            TEXT
            );

            CREATE TABLE match_documents (
              match_id INTEGER NOT NULL REFERENCES matches(id) ON DELETE CASCADE,
              kind     TEXT NOT NULL,
              encoding TEXT NOT NULL DEFAULT 'gzip',
              data     BLOB NOT NULL,
              PRIMARY KEY (match_id, kind)
            );

            CREATE TABLE metric_values (
              match_id INTEGER NOT NULL REFERENCES matches(id) ON DELETE CASCADE,
              metric   TEXT NOT NULL,
              value    REAL NOT NULL,
              PRIMARY KEY (match_id, metric)
            );
            CREATE INDEX ix_metric_values_metric ON metric_values(metric);

            CREATE TABLE sessions (
              guid             TEXT PRIMARY KEY,
              started_utc      TEXT,
              ended_utc        TEXT,
              mouse_path       TEXT,
              keyboard_path    TEXT,
              match_id         INTEGER,
              ingested         INTEGER NOT NULL DEFAULT 0,
              delete_after_utc TEXT
            );

            CREATE TABLE jobs (
              id               INTEGER PRIMARY KEY AUTOINCREMENT,
              match_id         INTEGER UNIQUE,
              share_code       TEXT,
              reservation_id   INTEGER,
              token            INTEGER,
              state            TEXT NOT NULL,
              step             TEXT,
              approved         INTEGER NOT NULL DEFAULT 0,
              notified         INTEGER NOT NULL DEFAULT 0,
              needs_manual     INTEGER NOT NULL DEFAULT 0,
              attempts         INTEGER NOT NULL DEFAULT 0,
              next_try_utc     TEXT,
              last_error       TEXT,
              demo_path        TEXT,
              demo_url         TEXT,
              info_path        TEXT,
              trigger_count    INTEGER NOT NULL DEFAULT 0,
              last_trigger_utc TEXT,
              match_time_utc   TEXT,
              source           TEXT,
              created_utc      TEXT NOT NULL,
              updated_utc      TEXT NOT NULL
            );
            CREATE INDEX ix_jobs_state ON jobs(state);

            CREATE TABLE share_code_chain (
              steam_id    TEXT PRIMARY KEY,
              last_code   TEXT NOT NULL,
              updated_utc TEXT NOT NULL
            );
            """),
        (2, """
            ALTER TABLE jobs ADD COLUMN payload_json TEXT;
            ALTER TABLE matches ADD COLUMN subject TEXT NOT NULL DEFAULT 'owner';
            CREATE INDEX ix_matches_subject ON matches(subject, ended_utc DESC);
            """)
    ];

    /// <summary>Schema 1 only; tests use it to check the upgrade path of databases created before schema 2.</summary>
    internal static void CreateVersion1ForTests(string path)
    {
        var db = new IngestDb(path, readOnly: false);
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        using (var cmd = c.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = Migrations[0].Sql + "\nPRAGMA user_version = 1;";
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }
}
