using AimDNA.Ingest;
using Microsoft.Data.Sqlite;

namespace AimDNA.Starter.Tests;

public sealed class AppDataPathsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "aimdna-appdata-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void MovesLegacyFolderAndRewritesStoredPaths()
    {
        var legacy = Path.Combine(_dir, "MyszApp");
        var root = Path.Combine(_dir, "AimDNA");
        Directory.CreateDirectory(Path.Combine(legacy, "logs"));
        File.WriteAllText(Path.Combine(legacy, "settings.json"), "{}");
        Directory.CreateDirectory(Path.Combine(root, "logger")); // publish output already there

        var db = Path.Combine(legacy, "matches.db");
        using (var c = new SqliteConnection($"Data Source={db};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "CREATE TABLE sessions (mouse_path TEXT, keyboard_path TEXT); INSERT INTO sessions VALUES ($m, NULL);";
            cmd.Parameters.AddWithValue("$m", Path.Combine(legacy, "logs", "a.mll.gz"));
            cmd.ExecuteNonQuery();
        }

        var moved = AppDataPaths.MigrateLegacy(legacy, root);

        Assert.Equal(3, moved);
        Assert.False(Directory.Exists(legacy));
        Assert.True(File.Exists(Path.Combine(root, "settings.json")));
        using var check = new SqliteConnection($"Data Source={Path.Combine(root, "matches.db")};Pooling=False");
        check.Open();
        using var read = check.CreateCommand();
        read.CommandText = "SELECT mouse_path FROM sessions";
        Assert.Equal(Path.Combine(root, "logs", "a.mll.gz"), read.ExecuteScalar());
    }

    [Fact]
    public void KeepsExistingEntriesInTheNewFolder()
    {
        var legacy = Path.Combine(_dir, "MyszApp");
        var root = Path.Combine(_dir, "AimDNA");
        Directory.CreateDirectory(legacy);
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(legacy, "settings.json"), "old");
        File.WriteAllText(Path.Combine(root, "settings.json"), "new");

        Assert.Equal(0, AppDataPaths.MigrateLegacy(legacy, root));
        Assert.Equal("new", File.ReadAllText(Path.Combine(root, "settings.json")));
        Assert.True(File.Exists(Path.Combine(legacy, "settings.json")));
    }
}
