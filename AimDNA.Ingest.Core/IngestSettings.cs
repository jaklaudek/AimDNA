using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AimDNA.Ingest;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum IngestMode
{
    /// <summary>Nothing is polled or processed.</summary>
    Off,

    /// <summary>Windows notification "Niezły mecz…"; processing starts after the user clicks it.</summary>
    Notify,

    /// <summary>Everything runs in the background; a "statystyki gotowe" notification at the end.</summary>
    Auto
}

/// <summary>Non-secret ingest options (stored in settings.json; secrets live in <see cref="SecretStore"/>).</summary>
public sealed class IngestSettings
{
    public IngestMode Mode { get; set; } = IngestMode.Notify;

    /// <summary>Keep the .dem after a successful import.</summary>
    public bool KeepDemo { get; set; }

    /// <summary>Replace other players' names/SteamIDs in the database with aliases.</summary>
    public bool AnonymizeOthers { get; set; }

    public int PollMinutes { get; set; } = 5;

    /// <summary>Mouse/keyboard logs of already imported matches are deleted after this many days (0 = never).</summary>
    public int LogRetentionDays { get; set; } = 30;

    public int FailedDemoRetentionDays { get; set; } = 7;

    /// <summary>Heavy steps (parsing, features) wait until cs2.exe is closed.</summary>
    public bool HeavyStepsOnlyWhenCs2Closed { get; set; } = true;

    /// <summary>Ask the CS2 client (steam://rungame … csgo_download_match) to download new matches.</summary>
    public bool AutoDownloadViaCs2 { get; set; } = true;

    /// <summary>Override for the game's replays folder; empty = auto-detect from Steam.</summary>
    public string? ReplaysDirectory { get; set; }

    /// <summary>Database location; empty = %LOCALAPPDATA%\AimDNA\matches.db.</summary>
    public string? DatabasePath { get; set; }

    public string DashboardUrl { get; set; } = "http://localhost:5013";

    /// <summary>Optional command (exe path, optionally followed by arguments) that starts the Web dashboard when it is not running.</summary>
    public string? DashboardLaunchCommand { get; set; }

    /// <summary>Where the Steam connection data came from: "web" (onboarding page) or "tray" (this app's settings window).</summary>
    public string? ConfiguredVia { get; set; }

    public DateTimeOffset? ConfiguredUtc { get; set; }

    /// <summary>Steam nick seen at sign-in on the Web page (display only).</summary>
    public string? ConfiguredName { get; set; }

    /// <summary>Environment variable that overrides the default database location (tests, portable setups).</summary>
    public const string DatabasePathVariable = "AIMDNA_DB_PATH";

    public static string DefaultDatabasePath() =>
        Environment.GetEnvironmentVariable(DatabasePathVariable) is { Length: > 0 } fromEnv
            ? fromEnv
            : AppDataPaths.File("matches.db");

    public string EffectiveDatabasePath() =>
        string.IsNullOrWhiteSpace(DatabasePath) ? DefaultDatabasePath() : DatabasePath!;

    /// <summary>Environment variable that overrides the working folder (isolated demo runs and their worker processes).</summary>
    public const string WorkRootVariable = "AIMDNA_WORK_ROOT";

    public static string DefaultWorkRoot() =>
        Environment.GetEnvironmentVariable(WorkRootVariable) is { Length: > 0 } fromEnv
            ? fromEnv
            : AppDataPaths.File("ingest");

    public string MatchUrl(long matchId) =>
        $"{DashboardUrl.TrimEnd('/')}/blazor?match={matchId}";
}

public static class SecretKeys
{
    public const string SteamApiKey = "steam_api_key";
    public const string AuthCode = "game_auth_code";

    /// <summary>Steam account used only for short CS2 Game Coordinator sessions (demo URL resolve).</summary>
    public const string SteamGcUsername = "steam_gc_username";

    /// <summary>Refresh / access token from SteamKit logon (never a password on disk after first login).</summary>
    public const string SteamGcAccessToken = "steam_gc_access_token";
}

/// <summary>
/// Small key/value store protected with Windows DPAPI (current user). The file holds one encrypted blob,
/// so neither names nor values are readable on disk.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class SecretStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MyszApp.Ingest.secrets.v1"); // old name kept: changing it breaks existing secrets.bin

    private readonly string _path;

    public SecretStore(string? path = null)
    {
        _path = path ?? AppDataPaths.File("secrets.bin");
    }

    public string FilePath => _path;

    public string? Get(string key) => Load().TryGetValue(key, out var value) && value.Length > 0 ? value : null;

    public void Set(string key, string? value)
    {
        var all = Load();
        if (string.IsNullOrEmpty(value))
        {
            all.Remove(key);
        }
        else
        {
            all[key] = value;
        }

        Save(all);
    }

    public void Clear()
    {
        if (File.Exists(_path))
        {
            File.Delete(_path);
        }
    }

    private Dictionary<string, string> Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return new Dictionary<string, string>();
            }

            var plain = ProtectedData.Unprotect(File.ReadAllBytes(_path), Entropy, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(plain) ?? new Dictionary<string, string>();
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or IOException)
        {
            return new Dictionary<string, string>();
        }
    }

    private void Save(Dictionary<string, string> all)
    {
        var dir = System.IO.Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var protectedBytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(all), Entropy, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(_path, protectedBytes);
    }
}
