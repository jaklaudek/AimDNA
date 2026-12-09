using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using AimDNA.Ingest;

namespace AimDNA.Starter.Tests;

internal sealed class CoordinatorFixture : IDisposable
{
    public const string AppKey = "0123456789ABCDEF0123456789ABCDEF";
    public const string OtherKey = "FEDCBA9876543210FEDCBA9876543210";
    public const string Auth = "ABCD-EFGHI-JKLM";
    public const string SteamText = "76561198000000001";
    public const ulong Steam = 76561198000000001UL;

    private readonly Control _ui = new();
    private readonly NotifyIcon _icon = new();

    public CoordinatorFixture(IngestMode mode = IngestMode.Off, Func<HttpRequestMessage, HttpResponseMessage>? respond = null)
    {
        Dir = Path.Combine(Path.GetTempPath(), "aimdna-coord-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Dir);
        IngestCoordinator.LogDirectoryOverride = Path.Combine(Dir, "log");
        SettingsPath = Path.Combine(Dir, "settings.json");
        Store = new AppSettingsStore(SettingsPath);
        Store.Save(new AppSettings
        {
            LogsDirectory = Path.Combine(Dir, "logs"),
            Ingest = new IngestSettings { DatabasePath = Path.Combine(Dir, "matches.db"), Mode = mode }
        });
        Secrets = new SecretStore(Path.Combine(Dir, "secrets.bin"));
        Http = new RecordingHandler(respond ?? (_ => StubHandler.Json("{}", HttpStatusCode.Accepted)));
        Coordinator = new IngestCoordinator(Store, _icon, _ui, () => false, id => SteamChanged = id, Secrets, new HttpClient(Http));
    }

    public string Dir { get; }

    public string SettingsPath { get; }

    public AppSettingsStore Store { get; }

    public SecretStore Secrets { get; }

    public RecordingHandler Http { get; }

    public IngestCoordinator Coordinator { get; }

    public ulong? SteamChanged { get; private set; }

    public static BridgeConfigureRequest Request(string? auth = Auth, string? share = null, string? apiKey = AppKey) =>
        new(SteamText, auth, share ?? SampleCodes.Premier, apiKey, "Kowalski");

    public void SetMode(IngestMode mode)
    {
        var app = Store.Load();
        app.EffectiveIngest.Mode = mode;
        Store.Save(app);
    }

    public void Dispose()
    {
        Coordinator.Dispose();
        _icon.Dispose();
        _ui.Dispose();
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(Dir, recursive: true);
        }
        catch (IOException)
        {
            // Temp folder cleanup is best effort.
        }
    }
}

public sealed class LoggerBridgeHandlerTests
{
    [Fact]
    public async Task ConfigureStoresTheDataAndImmediatelyChecksSteam()
    {
        using var fixture = new CoordinatorFixture();

        var result = await fixture.Coordinator.ConfigureAsync(CoordinatorFixture.Request(), CancellationToken.None);

        Assert.True(result.Saved);
        Assert.Equal("NoNewMatch", result.CheckStatus);
        var app = fixture.Store.Load();
        Assert.Equal(CoordinatorFixture.Steam, app.LocalPlayerSteamId);
        Assert.Equal(CoordinatorFixture.Steam, fixture.SteamChanged);
        Assert.Equal("web", app.Ingest!.ConfiguredVia);
        Assert.Equal("Kowalski", app.Ingest.ConfiguredName);
        Assert.NotNull(app.Ingest.ConfiguredUtc);
        Assert.Equal(CoordinatorFixture.Auth, fixture.Secrets.Get(SecretKeys.AuthCode));
        var call = Assert.Single(fixture.Http.Calls);
        var query = System.Web.HttpUtility.ParseQueryString(call.Uri.Query);
        Assert.Equal(CoordinatorFixture.AppKey, query["key"]);
        Assert.Equal(CoordinatorFixture.SteamText, query["steamid"]);
        Assert.Equal(CoordinatorFixture.Auth, query["steamidkey"]);
        Assert.Equal(SampleCodes.Premier, query["knowncode"]);
    }

    [Fact]
    public async Task SecretsAreEncryptedAndNeverWrittenToSettingsJson()
    {
        using var fixture = new CoordinatorFixture();

        await fixture.Coordinator.ConfigureAsync(CoordinatorFixture.Request(), CancellationToken.None);

        var json = File.ReadAllText(fixture.SettingsPath);
        Assert.DoesNotContain(CoordinatorFixture.Auth, json);
        Assert.DoesNotContain(CoordinatorFixture.AppKey, json);
        var secretFile = File.ReadAllBytes(fixture.Secrets.FilePath);
        var asText = System.Text.Encoding.UTF8.GetString(secretFile);
        Assert.DoesNotContain(CoordinatorFixture.Auth, asText);
        Assert.DoesNotContain(CoordinatorFixture.AppKey, asText);
    }

    [Fact]
    public async Task WebKeyIsAdoptedWhenTheLoggerHasNone()
    {
        using var fixture = new CoordinatorFixture();

        await fixture.Coordinator.ConfigureAsync(CoordinatorFixture.Request(apiKey: CoordinatorFixture.AppKey), CancellationToken.None);

        Assert.Equal(CoordinatorFixture.AppKey, fixture.Secrets.Get(SecretKeys.SteamApiKey));
    }

    [Fact]
    public async Task LoggerKeepsItsOwnKeyWhenItAlreadyHasOne()
    {
        using var fixture = new CoordinatorFixture();
        fixture.Secrets.Set(SecretKeys.SteamApiKey, CoordinatorFixture.OtherKey);

        await fixture.Coordinator.ConfigureAsync(CoordinatorFixture.Request(apiKey: CoordinatorFixture.AppKey), CancellationToken.None);

        Assert.Equal(CoordinatorFixture.OtherKey, fixture.Secrets.Get(SecretKeys.SteamApiKey));
        var query = System.Web.HttpUtility.ParseQueryString(Assert.Single(fixture.Http.Calls).Uri.Query);
        Assert.Equal(CoordinatorFixture.OtherKey, query["key"]);
    }

    [Fact]
    public async Task WithoutAnyKeyTheDataIsSavedButTheCheckIsSkipped()
    {
        using var fixture = new CoordinatorFixture();

        var result = await fixture.Coordinator.ConfigureAsync(CoordinatorFixture.Request(apiKey: null), CancellationToken.None);

        Assert.True(result.Saved);
        Assert.Equal("skipped", result.CheckStatus);
        Assert.Contains("klucza", result.CheckMessage);
        Assert.Empty(fixture.Http.Calls);
        Assert.Equal(CoordinatorFixture.Auth, fixture.Secrets.Get(SecretKeys.AuthCode));
    }

    [Fact]
    public async Task MissingAuthCodeWhenTheLoggerHasNoneChangesNothing()
    {
        using var fixture = new CoordinatorFixture();

        var result = await fixture.Coordinator.ConfigureAsync(CoordinatorFixture.Request(auth: null), CancellationToken.None);

        Assert.False(result.Saved);
        Assert.Contains(InputValidation.AuthCodeField, result.FieldErrors!.Keys);
        Assert.Null(fixture.Store.Load().LocalPlayerSteamId);
        Assert.Null(fixture.Secrets.Get(SecretKeys.AuthCode));
        Assert.Empty(fixture.Http.Calls);
    }

    [Fact]
    public async Task MissingShareCodeForANewAccountChangesNothing()
    {
        using var fixture = new CoordinatorFixture();
        var request = new BridgeConfigureRequest(CoordinatorFixture.SteamText, CoordinatorFixture.Auth, null, CoordinatorFixture.AppKey, null);

        var result = await fixture.Coordinator.ConfigureAsync(request, CancellationToken.None);

        Assert.False(result.Saved);
        Assert.Contains(InputValidation.ShareCodeField, result.FieldErrors!.Keys);
        Assert.Null(fixture.Secrets.Get(SecretKeys.AuthCode));
        Assert.Null(fixture.Secrets.Get(SecretKeys.SteamApiKey));
    }

    [Fact]
    public async Task SecondCallMayOmitCodesAlreadyStored()
    {
        using var fixture = new CoordinatorFixture();
        await fixture.Coordinator.ConfigureAsync(CoordinatorFixture.Request(), CancellationToken.None);

        var second = await fixture.Coordinator.ConfigureAsync(
            new BridgeConfigureRequest(CoordinatorFixture.SteamText, null, null, null, "Kowalski"), CancellationToken.None);

        Assert.True(second.Saved);
        Assert.Equal(2, fixture.Http.Calls.Count);
        var query = System.Web.HttpUtility.ParseQueryString(fixture.Http.Calls[1].Uri.Query);
        Assert.Equal(CoordinatorFixture.Auth, query["steamidkey"]);
        Assert.Equal(SampleCodes.Premier, query["knowncode"]);
    }

    [Fact]
    public async Task NewShareCodeReplacesTheChain()
    {
        using var fixture = new CoordinatorFixture();
        await fixture.Coordinator.ConfigureAsync(CoordinatorFixture.Request(), CancellationToken.None);

        await fixture.Coordinator.ConfigureAsync(CoordinatorFixture.Request(auth: null, share: SampleCodes.CodeA), CancellationToken.None);

        var status = await fixture.Coordinator.GetStatusAsync(CancellationToken.None);
        Assert.Equal(SampleCodes.CodeA, status.LastShareCode);
    }

    [Fact]
    public async Task SteamRejectingTheCodesIsReportedButTheDataStaysSaved()
    {
        using var fixture = new CoordinatorFixture(respond: _ => StubHandler.Json("{}", HttpStatusCode.Forbidden));

        var result = await fixture.Coordinator.ConfigureAsync(CoordinatorFixture.Request(), CancellationToken.None);

        Assert.True(result.Saved);
        Assert.Equal("Unauthorized", result.CheckStatus);
        Assert.Equal("web", fixture.Store.Load().Ingest!.ConfiguredVia);
    }

    [Fact]
    public async Task NewerMatchIsReportedByTheCheck()
    {
        using var fixture = new CoordinatorFixture(respond: _ =>
            StubHandler.Json($$"""{"result":{"nextcode":"{{SampleCodes.CodeA}}"} }"""));

        var result = await fixture.Coordinator.ConfigureAsync(CoordinatorFixture.Request(), CancellationToken.None);

        Assert.Equal("NewCode", result.CheckStatus);
        Assert.Contains("nowszy", result.CheckMessage);
    }

    [Fact]
    public async Task FreshLoggerReportsNothingConfigured()
    {
        using var fixture = new CoordinatorFixture(IngestMode.Notify);

        var status = await fixture.Coordinator.GetStatusAsync(CancellationToken.None);

        Assert.Null(status.SteamId);
        Assert.False(status.HasAuthCode);
        Assert.False(status.HasApiKey);
        Assert.Null(status.ConfiguredVia);
        Assert.Equal("Notify", status.Mode);
        Assert.Contains("Brakuje", status.ImportState);
    }

    [Fact]
    public async Task StatusDescribesTheImportStateAfterConfiguration()
    {
        using var fixture = new CoordinatorFixture();
        await fixture.Coordinator.ConfigureAsync(CoordinatorFixture.Request(), CancellationToken.None);

        var off = await fixture.Coordinator.GetStatusAsync(CancellationToken.None);
        fixture.SetMode(IngestMode.Notify);
        var ready = await fixture.Coordinator.GetStatusAsync(CancellationToken.None);

        Assert.Contains("wyłączony", off.ImportState);
        Assert.Contains("Gotowy", ready.ImportState);
        Assert.Equal(CoordinatorFixture.SteamText, ready.SteamId);
        Assert.True(ready.HasAuthCode);
        Assert.True(ready.HasApiKey);
        Assert.Equal("web", ready.ConfiguredVia);
        Assert.Equal("Kowalski", ready.ConfiguredName);
        Assert.Equal(SampleCodes.Premier, ready.LastShareCode);
        Assert.Contains("po połączeniu ze stroną", ready.LastPollMessage);
    }

    [Fact]
    public async Task StatusJsonNeverContainsSecrets()
    {
        using var fixture = new CoordinatorFixture();
        await fixture.Coordinator.ConfigureAsync(CoordinatorFixture.Request(), CancellationToken.None);

        var json = JsonSerializer.Serialize(await fixture.Coordinator.GetStatusAsync(CancellationToken.None), BridgeProtocol.Json);

        Assert.DoesNotContain(CoordinatorFixture.Auth, json);
        Assert.DoesNotContain(CoordinatorFixture.AppKey, json);
    }

    [Fact]
    public async Task WholeFlowWorksOverARealPipeWithTheCoordinatorAsHandler()
    {
        using var fixture = new CoordinatorFixture();
        var info = Path.Combine(fixture.Dir, "bridge.json");
        using var server = new BridgeServer(fixture.Coordinator, "AimDNA.Test." + Guid.NewGuid().ToString("N"), null, info);
        server.Start();
        var client = new BridgeClient(info);

        var before = await client.GetStatusAsync();
        var configured = await client.ConfigureAsync(CoordinatorFixture.Request());
        var after = await client.GetStatusAsync();

        Assert.True(before.Ok);
        Assert.Null(before.Data!.ConfiguredVia);
        Assert.True(configured.Ok);
        Assert.True(configured.Data!.Saved);
        Assert.Equal("web", after.Data!.ConfiguredVia);
        Assert.Equal(CoordinatorFixture.SteamText, after.Data.SteamId);
        Assert.True(after.Data.HasAuthCode);
    }

    [Fact]
    public async Task BadDataOverThePipeNeverReachesTheCoordinator()
    {
        using var fixture = new CoordinatorFixture();
        var info = Path.Combine(fixture.Dir, "bridge.json");
        using var server = new BridgeServer(fixture.Coordinator, "AimDNA.Test." + Guid.NewGuid().ToString("N"), null, info);
        server.Start();

        var result = await new BridgeClient(info).ConfigureAsync(CoordinatorFixture.Request(auth: "garbage"));

        Assert.Equal(BridgeOutcome.Rejected, result.Outcome);
        Assert.Null(fixture.Store.Load().LocalPlayerSteamId);
    }
}

public sealed class IngestSettingsFormSourceTests
{
    private static IEnumerable<Control> All(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var nested in All(child))
            {
                yield return nested;
            }
        }
    }

    private static IngestSettingsForm Form(IngestSettings settings) =>
        new(settings, CoordinatorFixture.Steam, SampleCodes.Premier, true, true, null, null);

    [Fact]
    public void FormShowsThatTheDataCameFromTheWebPage()
    {
        using var form = Form(new IngestSettings
        {
            ConfiguredVia = "web", ConfiguredName = "Kowalski",
            ConfiguredUtc = new DateTimeOffset(2026, 11, 3, 17, 50, 0, TimeSpan.Zero)
        });

        var label = All(form).OfType<Label>().Single(l => l.Text.StartsWith("Dane połączone ze strony Web", StringComparison.Ordinal));

        Assert.Contains("Kowalski", label.Text);
    }

    [Fact]
    public void FormShowsTrayAsTheSourceWhenTypedThere()
    {
        using var form = Form(new IngestSettings { ConfiguredVia = "tray", ConfiguredUtc = DateTimeOffset.UtcNow });

        Assert.Contains(All(form).OfType<Label>(), l => l.Text.StartsWith("Dane wpisane w tym oknie", StringComparison.Ordinal));
    }

    [Fact]
    public void FormWithoutASourceShowsNoSourceLine()
    {
        using var form = Form(new IngestSettings());

        Assert.DoesNotContain(All(form).OfType<Label>(), l => l.Text.StartsWith("Dane ", StringComparison.Ordinal));
    }

    [Fact]
    public void ResultKeepsTheRecordedSource()
    {
        var when = new DateTimeOffset(2026, 11, 3, 17, 50, 0, TimeSpan.Zero);
        using var form = Form(new IngestSettings { ConfiguredVia = "web", ConfiguredName = "Kowalski", ConfiguredUtc = when });

        var result = form.Result().Settings;

        Assert.Equal("web", result.ConfiguredVia);
        Assert.Equal("Kowalski", result.ConfiguredName);
        Assert.Equal(when, result.ConfiguredUtc);
    }

    [Fact]
    public void SaveAndCancelLiveInADockedBarOutsideTheScrollingBody()
    {
        using var form = Form(new IngestSettings());

        var save = All(form).OfType<Button>().Single(b => b.Text == "Zapisz");
        var cancel = All(form).OfType<Button>().Single(b => b.Text == "Anuluj");

        Assert.Equal(DockStyle.Bottom, save.Parent!.Dock);
        Assert.Same(save.Parent, cancel.Parent);
        Assert.False(((ScrollableControl)save.Parent).AutoScroll);
        Assert.Contains(form.Controls.OfType<Panel>(), p => p.Dock == DockStyle.Fill && p.AutoScroll);
    }

    [Fact]
    public void ClientHeightNeverExceedsTheScreenSoTheBarStaysVisible()
    {
        using var form = Form(new IngestSettings());

        var screen = Screen.PrimaryScreen?.WorkingArea.Height ?? 1000;

        Assert.True(form.ClientSize.Height <= screen, $"{form.ClientSize.Height} > {screen}");
    }

    [Fact]
    public void ConfiguredMomentIsDisplayedInLocalTime()
    {
        var when = new DateTimeOffset(2026, 11, 3, 17, 50, 0, TimeSpan.Zero);
        using var form = Form(new IngestSettings { ConfiguredVia = "web", ConfiguredUtc = when });

        var label = All(form).OfType<Label>().Single(l => l.Text.StartsWith("Dane połączone", StringComparison.Ordinal));

        Assert.Contains(when.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), label.Text);
    }
}
