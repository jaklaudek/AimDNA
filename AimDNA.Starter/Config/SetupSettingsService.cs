using System.Globalization;
using AimDNA.Ingest;

namespace AimDNA.Starter;

/// <summary>What the logger knows about the Steam link (secrets themselves never leave the logger).</summary>
internal sealed record SetupSteamLink(bool HasAuthCode, bool HasShareCode);

/// <summary>
/// Single source of truth for the setup wizard: maps <see cref="AppSettings"/> (settings.json) to <see cref="SetupProfile"/>
/// and back. The tray wizard calls it directly, the Web page through the bridge; <see cref="Changed"/> tells the tray
/// (host fields, open wizard) about saves from either side.
/// </summary>
internal sealed class SetupSettingsService
{
    private readonly AppSettingsStore _store;
    private readonly Func<IReadOnlyDictionary<string, string>> _readCvars;
    private readonly object _gate = new();

    public SetupSettingsService(AppSettingsStore store, Func<IReadOnlyDictionary<string, string>>? readCvars = null)
    {
        _store = store;
        _readCvars = readCvars ?? (() => ConfigScanner.ReadMouseCvars());
    }

    /// <summary>Raised after every successful save (on the thread that saved).</summary>
    public event Action<SetupState>? Changed;

    /// <summary>Set by the ingest coordinator; null in the logger-only build (no Steam / import steps).</summary>
    public Func<ulong?, SetupSteamLink>? SteamLink { get; set; }

    public bool ImportAvailable => SteamLink is not null;

    public SetupDetected Detect()
    {
        IReadOnlyDictionary<string, string> cvars;
        try
        {
            cvars = _readCvars();
        }
        catch (Exception)
        {
            cvars = new Dictionary<string, string>();
        }

        double? Read(string name) =>
            cvars.TryGetValue(name, out var raw) && SetupValidator.TryParseDecimal(raw, out var v) ? v : null;

        var accel = Read("m_customaccel");
        var any = cvars.Count > 0;
        return new SetupDetected(
            Read("sensitivity"),
            Read("zoom_sensitivity_ratio"),
            Read("m_yaw"),
            accel is null ? null : accel.Value != 0,
            any ? "config CS2 na tym komputerze (cs2_user_convars / config.cfg / autoexec.cfg)" : null);
    }

    public SetupState GetState()
    {
        lock (_gate)
        {
            return BuildState(_store.Load(), Detect());
        }
    }

    public SetupSaveResult Save(SetupSaveRequest request)
    {
        var errors = SetupValidator.Validate(request.Profile, request.Step);
        if (errors.Count > 0)
        {
            return new SetupSaveResult(false, string.Join(" ", errors.Values), errors, null);
        }

        SetupState state;
        lock (_gate)
        {
            var app = _store.Load();
            Apply(app, request.Profile);
            app.SetupUpdatedVia = request.Source is "tray" ? "tray" : "web";
            app.SetupUpdatedUtc = DateTimeOffset.UtcNow;
            app.SetupRevision++;
            _store.Save(app);
            state = BuildState(app, Detect());
        }

        Changed?.Invoke(state);
        return new SetupSaveResult(true, "Zapisano.", null, state);
    }

    public static SetupProfile ToProfile(AppSettings app)
    {
        var display = app.EffectiveDisplay;
        var ingest = app.Ingest ?? new IngestSettings();
        return new SetupProfile
        {
            MouseDpi = app.MouseDpi,
            MousePollingHz = app.MousePollingHz,
            Sensitivity = app.Sensitivity,
            ZoomSensitivityRatio = app.ZoomSensitivityRatio,
            DisplayPreset = display.Preset,
            RenderWidth = display.Width,
            RenderHeight = display.Height,
            Stretched = display.Stretched,
            MonitorWidth = display.MonitorWidth,
            MonitorHeight = display.MonitorHeight,
            ImportMode = ingest.Mode,
            KeepDemo = ingest.KeepDemo,
            AnonymizeOthers = ingest.AnonymizeOthers,
            Completed = app.SetupCompleted,
        };
    }

    /// <summary>Copies the wizard fields into <paramref name="app"/>; everything else (paths, secrets, Steam) stays.</summary>
    public static void Apply(AppSettings app, SetupProfile profile)
    {
        app.MouseDpi = profile.MouseDpi;
        app.MousePollingHz = profile.MousePollingHz;
        app.Sensitivity = profile.Sensitivity;
        app.ZoomSensitivityRatio = profile.ZoomSensitivityRatio;
        app.Display = SetupDisplayPresets.Find(profile.DisplayPreset) is not null
            ? DisplayProfile.FromPreset(profile.DisplayPreset)
            : DisplayProfile.CreateCustom(profile.RenderWidth, profile.RenderHeight, profile.Stretched, profile.MonitorWidth, profile.MonitorHeight);
        var ingest = app.Ingest ?? new IngestSettings();
        ingest.Mode = profile.ImportMode;
        ingest.KeepDemo = profile.KeepDemo;
        ingest.AnonymizeOthers = profile.AnonymizeOthers;
        app.Ingest = ingest;
        app.SetupCompleted |= profile.Completed;
    }

    private SetupState BuildState(AppSettings app, SetupDetected detected)
    {
        var link = SteamLink?.Invoke(app.LocalPlayerSteamId);
        return new SetupState(
            ToProfile(app),
            detected,
            app.LocalPlayerSteamId?.ToString(CultureInfo.InvariantCulture),
            app.Ingest?.ConfiguredName,
            link?.HasAuthCode ?? false,
            link?.HasShareCode ?? false,
            ImportAvailable,
            app.SetupUpdatedVia,
            app.SetupUpdatedUtc,
            app.SetupRevision);
    }
}
