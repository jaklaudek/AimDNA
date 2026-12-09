using Microsoft.Data.Sqlite;

namespace AimDNA.Ingest;

/// <summary>
/// %LOCALAPPDATA%\AimDNA: database, settings, secrets, logs. Older builds used %LOCALAPPDATA%\MyszApp;
/// <see cref="MigrateLegacy"/> moves that folder over once.
/// </summary>
public static class AppDataPaths
{
    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AimDNA");

    public static string LegacyRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MyszApp");

    public static string File(params string[] parts) => Path.Combine([Root, .. parts]);

    /// <summary>
    /// Moves entries from the legacy folder that do not exist in the new one yet, then rewrites stored
    /// paths in matches.db. Safe to call on every start; returns the number of moved entries.
    /// </summary>
    public static int MigrateLegacy() => MigrateLegacy(LegacyRoot, Root);

    internal static int MigrateLegacy(string legacyRoot, string root)
    {
        if (!Directory.Exists(legacyRoot))
        {
            return 0;
        }

        Directory.CreateDirectory(root);
        var moved = 0;
        foreach (var entry in Directory.EnumerateFileSystemEntries(legacyRoot))
        {
            var target = Path.Combine(root, Path.GetFileName(entry));
            if (System.IO.File.Exists(target) || Directory.Exists(target))
            {
                continue;
            }

            try
            {
                if (Directory.Exists(entry))
                {
                    Directory.Move(entry, target);
                }
                else
                {
                    System.IO.File.Move(entry, target);
                }

                moved++;
            }
            catch (IOException)
            {
                // Locked (old app still running) - next start tries again.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        var db = Path.Combine(root, "matches.db");
        if (moved > 0 && System.IO.File.Exists(db))
        {
            RewriteDbPaths(db, legacyRoot, root);
        }

        if (!Directory.EnumerateFileSystemEntries(legacyRoot).Any())
        {
            try { Directory.Delete(legacyRoot); } catch (IOException) { }
        }

        return moved;
    }

    // sessions/jobs keep absolute paths to logs and demos under the data folder.
    private static void RewriteDbPaths(string db, string legacyRoot, string root)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString());
        c.Open();
        var columns = new[] { ("sessions", "mouse_path"), ("sessions", "keyboard_path"), ("jobs", "demo_path"), ("jobs", "payload_json") };
        using var tx = c.BeginTransaction();
        foreach (var (table, column) in columns)
        {
            if (!HasColumn(c, table, column))
            {
                continue;
            }

            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"UPDATE {table} SET {column} = replace(replace({column}, $old, $new), $oldJson, $newJson) WHERE {column} LIKE $like";
            cmd.Parameters.AddWithValue("$old", legacyRoot);
            cmd.Parameters.AddWithValue("$new", root);
            cmd.Parameters.AddWithValue("$oldJson", legacyRoot.Replace(@"\", @"\\"));
            cmd.Parameters.AddWithValue("$newJson", root.Replace(@"\", @"\\"));
            cmd.Parameters.AddWithValue("$like", "%MyszApp%");
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    private static bool HasColumn(SqliteConnection c, string table, string column)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT 1 FROM pragma_table_info('{table}') WHERE name = $c";
        cmd.Parameters.AddWithValue("$c", column);
        return cmd.ExecuteScalar() is not null;
    }
}
