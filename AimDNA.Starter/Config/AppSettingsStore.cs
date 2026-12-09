using System.Text.Json;

namespace AimDNA.Starter;

internal sealed class AppSettingsStore
{
    private readonly string _settingsPath;

    public AppSettingsStore()
    {
        var appDir = AimDNA.Ingest.AppDataPaths.Root;
        Directory.CreateDirectory(appDir);
        _settingsPath = Path.Combine(appDir, "settings.json");
    }

    internal AppSettingsStore(string settingsPath)
    {
        _settingsPath = settingsPath;
    }

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_settingsPath))
            {
                return AppSettings.Default();
            }

            var json = File.ReadAllText(_settingsPath);
            var loaded = JsonSerializer.Deserialize<AppSettings>(json);
            if (loaded is null || string.IsNullOrWhiteSpace(loaded.LogsDirectory))
            {
                return AppSettings.Default();
            }

            return loaded;
        }
        catch
        {
            return AppSettings.Default();
        }
    }

    public void Save(AppSettings settings)
    {
        // The tray host rebuilds AppSettings from its own fields and does not know about Display,
        // which is edited by DisplaySettingsForm; keep the stored profile when the caller leaves it null.
        if ((settings.Display is null || settings.Ingest is null) && File.Exists(_settingsPath))
        {
            var stored = Load();
            settings.Display ??= stored.Display;
            settings.Ingest ??= stored.Ingest;
        }

        var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(_settingsPath, json);
    }
}

internal sealed class AppSettings
{
    public string LogsDirectory { get; set; } = "";
    public ulong? LocalPlayerSteamId { get; set; }

    /// <summary>Declared mouse polling rate; used to spread timestamps inside one Raw Input batch.</summary>
    public int MousePollingHz { get; set; } = 1000;

    public int? MouseDpi { get; set; }

    /// <summary>CS2 <c>sensitivity</c> confirmed in the setup wizard (pre-filled from the game's config).</summary>
    public double? Sensitivity { get; set; }

    public double? ZoomSensitivityRatio { get; set; }

    /// <summary>The setup wizard was finished at least once (otherwise the tray opens it on start).</summary>
    public bool SetupCompleted { get; set; }

    /// <summary>"tray" or "web": where the last wizard change came from.</summary>
    public string? SetupUpdatedVia { get; set; }

    public DateTimeOffset? SetupUpdatedUtc { get; set; }

    /// <summary>Incremented on every wizard save so the Web page and the tray notice changes.</summary>
    public long SetupRevision { get; set; }

    /// <summary>
    /// <see cref="MouseCaptureModes.RawInputUnthrottled"/> (default): Raw Input with the background-unthrottled flag,
    /// falling back to plain Raw Input; <see cref="MouseCaptureModes.RawInput"/>: plain RIDEV_INPUTSINK only.
    /// </summary>
    public string MouseCaptureMode { get; set; } = MouseCaptureModes.RawInputUnthrottled;

    /// <summary>In-game resolution / aspect; null = <see cref="DisplayProfile.Default"/> (1920x1080 16:9).</summary>
    public DisplayProfile? Display { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public DisplayProfile EffectiveDisplay => Display ?? DisplayProfile.Default;

    /// <summary>Automatic demo ingest options; null = defaults (secrets are never stored here).</summary>
    public AimDNA.Ingest.IngestSettings? Ingest { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public AimDNA.Ingest.IngestSettings EffectiveIngest => Ingest ??= new AimDNA.Ingest.IngestSettings();

    public static AppSettings Default()
    {
        return new AppSettings
        {
            LogsDirectory = AimDNA.Ingest.AppDataPaths.File("logs"),
            LocalPlayerSteamId = null
        };
    }
}

internal static class MouseCaptureModes
{
    public const string RawInputUnthrottled = "RawInputUnthrottled";
    public const string RawInput = "RawInput";

    public static string Normalize(string? mode) =>
        string.Equals(mode?.Trim(), RawInput, StringComparison.OrdinalIgnoreCase) ? RawInput : RawInputUnthrottled;
}
