using Microsoft.Data.Sqlite;
using AimDNA.Ingest;

namespace AimDNA.Starter.Tests;

/// <summary>Unique temp directory with a database inside; pooled SQLite handles are released before deletion.</summary>
internal sealed class IngestFixture : IDisposable
{
    public IngestFixture()
    {
        Dir = Path.Combine(Path.GetTempPath(), "aimdna-ingest-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Dir);
        Clock = new FakeClock(new DateTimeOffset(2026, 11, 3, 12, 0, 0, TimeSpan.Zero));
        Db = IngestDb.OpenReadWrite(Path.Combine(Dir, "matches.db"));
        Store = new MatchStore(Db);
        Queue = new JobQueue(Db, Clock.Now);
    }

    public string Dir { get; }

    public FakeClock Clock { get; }

    public IngestDb Db { get; }

    public MatchStore Store { get; }

    public JobQueue Queue { get; }

    public string File(string name, string content = "x")
    {
        var path = Path.Combine(Dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, content);
        return path;
    }

    public string NewDirectory(string name)
    {
        var path = Path.Combine(Dir, name);
        Directory.CreateDirectory(path);
        return path;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(Dir, recursive: true);
        }
        catch (IOException)
        {
            // Temp folder is cleaned by the OS eventually.
        }
    }
}

internal sealed class FakeClock
{
    private DateTimeOffset _now;

    public FakeClock(DateTimeOffset start)
    {
        _now = start;
    }

    public DateTimeOffset Now() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

internal static class SampleCodes
{
    public const string Premier = "CSGO-qvw6W-pcSuz-UVyRA-4rNyA-UqTiA";
    public const string CodeA = "CSGO-GADqf-jjyJ8-cSP2r-smZRo-TO2xK";
    public const string CodeB = "CSGO-tqboe-XUxQS-rieDD-ynNY2-KWtrD";

    public static MatchWrite Match(long id, string map = "de_dust2", DateTimeOffset? ended = null)
    {
        var write = new MatchWrite
        {
            Id = id,
            MapName = map,
            EndedUtc = ended ?? new DateTimeOffset(2026, 11, 1, 20, 0, 0, TimeSpan.Zero),
            ScoreLocal = 13,
            ScoreEnemy = 7,
            Result = "win",
            LocalPlayerName = "me",
            LocalSteamId = "76561198294090615",
            SyncStatus = SyncStatuses.Ok,
            Overall = 61.5,
            Archetype = "Trader",
            FeaturesJson = "{\"SchemaVersion\":\"x\"}",
            SlimJson = "{\"MapName\":\"de_dust2\"}",
            FeaturesSchemaVersion = "x"
        };
        write.Players.Add(new MatchPlayerRow { SteamId = "76561198294090615", Name = "me", Team = "CT", IsLocal = true, Kills = 20, Deaths = 10, Assists = 3, Adr = 90, HsPercent = 40 });
        write.Players.Add(new MatchPlayerRow { SteamId = "76561198000000002", Name = "other", Team = "Terrorist" });
        write.Rounds.Add(new MatchRoundRow { RoundNo = 1, WinnerSide = "CounterTerrorist", LocalSide = "CounterTerrorist", StartTick = 100, EndTick = 900 });
        write.Events.Add(new MatchEventRow { RoundNo = 1, Tick = 400, Kind = "kill", ActorSteamId = "76561198294090615", TargetSteamId = "76561198000000002", Weapon = "ak47", Headshot = true });
        write.Metrics["profile.overall"] = 61.5;
        write.Metrics["rt.median_ms"] = 310;
        return write;
    }
}
