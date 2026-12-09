using AimDNA.Ingest;

namespace AimDNA.Starter.Tests;

public sealed class SetupWizardTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "aimdna-setup-" + Guid.NewGuid().ToString("N"));

    public SetupWizardTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private AppSettingsStore NewStore() => new(Path.Combine(_dir, "settings.json"));

    private static SetupSettingsService NewService(AppSettingsStore store, double? sens = 1.25) =>
        new(store, () => sens is null
            ? new Dictionary<string, string>()
            : new Dictionary<string, string> { ["sensitivity"] = sens.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), ["zoom_sensitivity_ratio"] = "0.9", ["m_customaccel"] = "0" });

    [Fact]
    public void StepsAreSharedAndLoggerOnlyHidesSteamAndImport()
    {
        Assert.Equal(["dpi", "sens", "polling", "display", "steam", "import", "done"], SetupSteps.All.Select(s => s.Id));
        Assert.Equal("Podaj swoje DPI", SetupSteps.Find("dpi")!.Question);
        Assert.NotEmpty(SetupSteps.Find("dpi")!.Help);
        Assert.DoesNotContain(SetupSteps.For(importAvailable: false), s => s.Id is "steam" or "import");
        Assert.True(SetupSteps.Find("steam")!.Optional);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(10, false)]
    [InlineData(800, true)]
    [InlineData(40000, false)]
    public void DpiValidation(int? dpi, bool ok)
    {
        var errors = SetupValidator.Validate(new SetupProfile { MouseDpi = dpi }, SetupSteps.Dpi);
        Assert.Equal(ok, !errors.ContainsKey(SetupFields.MouseDpi));
    }

    [Fact]
    public void ValidationIsLimitedToTheStep()
    {
        var profile = new SetupProfile { MouseDpi = 800, MousePollingHz = 999 };
        Assert.Empty(SetupValidator.Validate(profile, SetupSteps.Dpi));
        Assert.Contains(SetupFields.MousePollingHz, SetupValidator.Validate(profile, SetupSteps.Polling).Keys);
        Assert.Contains(SetupFields.Sensitivity, SetupValidator.Validate(profile).Keys);
    }

    [Fact]
    public void DecimalAcceptsCommaAndMathMatchesKnownValues()
    {
        Assert.True(SetupValidator.TryParseDecimal("1,25", out var v));
        Assert.Equal(1.25, v);
        Assert.Equal(1000, SetupMath.Edpi(800, 1.25));
        // 800 DPI × 1.25 sens, m_yaw 0.022 → 41.56 cm/360.
        Assert.Equal(41.56, SetupMath.CmPer360(800, 1.25)!.Value, 2);
        Assert.Null(SetupMath.CmPer360(null, 1.25));
    }

    [Fact]
    public void StateOffersSensitivityFromCs2Config()
    {
        var state = NewService(NewStore()).GetState();
        Assert.Null(state.Profile.Sensitivity);
        Assert.Equal(1.25, state.Detected.Sensitivity);
        Assert.Equal(0.9, state.Detected.ZoomSensitivityRatio);
        Assert.False(state.Detected.CustomAccel);
        Assert.False(state.ImportAvailable);
    }

    [Fact]
    public void SaveWritesSettingsJsonKeepsOtherFieldsAndRaisesChanged()
    {
        var store = NewStore();
        var seed = AppSettings.Default();
        seed.LogsDirectory = Path.Combine(_dir, "logs");
        seed.LocalPlayerSteamId = 76561198000000001;
        seed.MouseCaptureMode = MouseCaptureModes.RawInput;
        seed.Ingest = new IngestSettings { PollMinutes = 9, DashboardUrl = "http://localhost:6000" };
        store.Save(seed);

        var service = NewService(store);
        SetupState? seen = null;
        service.Changed += s => seen = s;
        var profile = service.GetState().Profile with
        {
            MouseDpi = 1600, Sensitivity = 0.8, MousePollingHz = 2000, ImportMode = IngestMode.Auto, KeepDemo = true
        };
        var result = service.Save(new SetupSaveRequest(profile.WithDisplayPreset(SetupDisplayPresets.Stretched1280x960), null, "tray"));

        Assert.True(result.Saved, result.Message);
        Assert.NotNull(seen);
        Assert.Equal(1, seen!.Revision);
        Assert.Equal("tray", seen.UpdatedVia);

        var stored = store.Load();
        Assert.Equal(1600, stored.MouseDpi);
        Assert.Equal(0.8, stored.Sensitivity);
        Assert.Equal(2000, stored.MousePollingHz);
        Assert.Equal(DisplayProfile.Stretched1280x960, stored.EffectiveDisplay.Preset);
        Assert.True(stored.EffectiveDisplay.Stretched);
        Assert.Equal(IngestMode.Auto, stored.EffectiveIngest.Mode);
        Assert.True(stored.EffectiveIngest.KeepDemo);
        // Not part of the wizard: untouched.
        Assert.Equal(seed.LogsDirectory, stored.LogsDirectory);
        Assert.Equal(76561198000000001UL, stored.LocalPlayerSteamId);
        Assert.Equal(MouseCaptureModes.RawInput, stored.MouseCaptureMode);
        Assert.Equal(9, stored.EffectiveIngest.PollMinutes);
        Assert.Equal("http://localhost:6000", stored.EffectiveIngest.DashboardUrl);
        Assert.False(stored.SetupCompleted);
    }

    [Fact]
    public void InvalidStepIsNotSaved()
    {
        var store = NewStore();
        var service = NewService(store);
        var result = service.Save(new SetupSaveRequest(new SetupProfile { MouseDpi = 5 }, SetupSteps.Dpi, "tray"));
        Assert.False(result.Saved);
        Assert.Contains(SetupFields.MouseDpi, result.FieldErrors!.Keys);
        Assert.Null(store.Load().MouseDpi);
    }

    [Fact]
    public void CustomDisplayRoundTrips()
    {
        var store = NewStore();
        var service = NewService(store);
        var profile = new SetupProfile
        {
            MouseDpi = 400, Sensitivity = 2, DisplayPreset = SetupDisplayPresets.Custom,
            RenderWidth = 1440, RenderHeight = 1080, Stretched = true, MonitorWidth = 2560, MonitorHeight = 1440, Completed = true
        };
        Assert.True(service.Save(new SetupSaveRequest(profile, SetupSteps.Done, "web")).Saved);
        var back = service.GetState().Profile;
        Assert.Equal(SetupDisplayPresets.Custom, back.DisplayPreset);
        Assert.Equal((1440, 1080, 2560, 1440, true), (back.RenderWidth, back.RenderHeight, back.MonitorWidth, back.MonitorHeight, back.Stretched));
        Assert.True(back.Completed);
        Assert.True(store.Load().SetupCompleted);
    }

    [Fact]
    public async Task WebSavesThroughBridgeAndTrayServiceSeesIt()
    {
        var store = NewStore();
        var service = NewService(store);
        service.SteamLink = _ => new SetupSteamLink(true, false);
        SetupState? trayView = null;
        service.Changed += s => trayView = s;

        using var fixture = new BridgeFixture();
        using var server = new BridgeServer(new SetupHandler(service), fixture.PipeName, null, fixture.InfoPath);
        server.Start();
        var client = fixture.Client;

        var loaded = await client.GetSetupAsync();
        Assert.True(loaded.Ok, loaded.Message);
        Assert.Equal(1.25, loaded.Data!.Detected.Sensitivity);
        Assert.True(loaded.Data.ImportAvailable);

        var bad = await client.SaveSetupAsync(new SetupSaveRequest(loaded.Data.Profile with { MouseDpi = 3 }, SetupSteps.Dpi));
        Assert.Equal(BridgeOutcome.Rejected, bad.Outcome);
        Assert.Contains(SetupFields.MouseDpi, bad.FieldErrors!.Keys);

        var unknown = await client.SaveSetupAsync(new SetupSaveRequest(loaded.Data.Profile, "nope"));
        Assert.Equal(BridgeOutcome.Error, unknown.Outcome);

        // The page cannot pretend to be the tray.
        var saved = await client.SaveSetupAsync(new SetupSaveRequest(loaded.Data.Profile with { MouseDpi = 800 }, SetupSteps.Dpi, "tray"));
        Assert.True(saved.Ok, saved.Message);
        Assert.True(saved.Data!.Saved);
        Assert.Equal(800, store.Load().MouseDpi);
        Assert.Equal(800, trayView!.Profile.MouseDpi);
        Assert.Equal("web", trayView.UpdatedVia);

        var again = await client.GetSetupAsync();
        Assert.Equal(800, again.Data!.Profile.MouseDpi);
        Assert.Equal(1, again.Data.Revision);
    }

    [Fact]
    public async Task OlderHandlerWithoutWizardAnswersUnsupported()
    {
        using var fixture = new BridgeFixture();
        fixture.StartServer();
        var result = await fixture.Client.GetSetupAsync();
        Assert.Equal(BridgeOutcome.Error, result.Outcome);
    }

    private sealed class SetupHandler(SetupSettingsService service) : IBridgeHandler
    {
        private readonly FakeBridgeHandler _inner = new();

        public Task<BridgeStatus> GetStatusAsync(CancellationToken ct) => _inner.GetStatusAsync(ct);

        public Task<string?> GetApiKeyAsync(CancellationToken ct) => _inner.GetApiKeyAsync(ct);

        public Task<BridgeConfigureResult> ConfigureAsync(BridgeConfigureRequest request, CancellationToken ct) => _inner.ConfigureAsync(request, ct);

        public Task<BridgeJobResult> JobActionAsync(BridgeJobRequest request, CancellationToken ct) => _inner.JobActionAsync(request, ct);

        public Task<BridgeUploadResult> UploadAsync(BridgeUploadRequest request, CancellationToken ct) => _inner.UploadAsync(request, ct);

        public Task<SetupState?> GetSetupAsync(CancellationToken ct) => Task.FromResult<SetupState?>(service.GetState());

        public Task<SetupSaveResult> SaveSetupAsync(SetupSaveRequest request, CancellationToken ct) => Task.FromResult(service.Save(request));
    }
}
