using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AimDNA.Ingest;
using AimDNA.Starter.Web;

namespace AimDNA.Starter.Tests;

internal static class ProfileXml
{
    public const ulong SteamId = 76561198000000001UL;

    public static string Sample(string nick = "Kowalski", string? avatar = "https://avatars.fastly.steamstatic.com/abc_full.jpg", ulong id = SteamId) =>
        $"""
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <profile>
            <steamID64>{id}</steamID64>
            <steamID><![CDATA[{nick}]]></steamID>
            <privacyState>public</privacyState>
            <avatarIcon><![CDATA[https://avatars.fastly.steamstatic.com/abc.jpg]]></avatarIcon>
            <avatarFull><![CDATA[{avatar}]]></avatarFull>
            <summary><![CDATA[Hello <b>world</b>]]></summary>
        </profile>
        """;
}

internal sealed class ListLogger<T> : ILogger<T>
{
    public List<string> Messages { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (Messages)
        {
            Messages.Add(formatter(state, exception));
            if (exception is not null)
            {
                Messages.Add(exception.ToString());
            }
        }
    }
}

public sealed class PublicProfileXmlTests
{
    [Fact]
    public void NickAndFullAvatarAreReadFromTheXml()
    {
        var profile = SteamProfileApi.ParseCommunityXml(ProfileXml.Sample(), ProfileXml.SteamId);

        Assert.NotNull(profile);
        Assert.Equal("Kowalski", profile!.Name);
        Assert.Equal("https://avatars.fastly.steamstatic.com/abc_full.jpg", profile.AvatarUrl);
        Assert.Equal("https://steamcommunity.com/profiles/76561198000000001", profile.ProfileUrl);
    }

    [Fact]
    public void AnotherAccountsXmlIsRejected() =>
        Assert.Null(SteamProfileApi.ParseCommunityXml(ProfileXml.Sample(id: 76561198000000002UL), ProfileXml.SteamId));

    [Theory]
    [InlineData("https://evil.example/a.jpg")]
    [InlineData("http://avatars.steamstatic.com/a.jpg")]
    [InlineData("javascript:alert(1)")]
    [InlineData("")]
    public void AvatarsFromOutsideSteamsCdnAreDropped(string avatar)
    {
        var profile = SteamProfileApi.ParseCommunityXml(ProfileXml.Sample(avatar: avatar), ProfileXml.SteamId);

        Assert.NotNull(profile);
        Assert.Null(profile!.AvatarUrl);
        Assert.Equal("Kowalski", profile.Name);
    }

    [Fact]
    public void NickIsSanitizedAndShortened()
    {
        var clean = SteamProfileApi.ParseCommunityXml(ProfileXml.Sample("Ala\tBob"), ProfileXml.SteamId);
        var truncated = SteamProfileApi.ParseCommunityXml(ProfileXml.Sample(new string('a', 100)), ProfileXml.SteamId);

        Assert.Equal("AlaBob", clean!.Name);
        Assert.Equal(64, truncated!.Name.Length);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not xml at all")]
    [InlineData("<response><error><![CDATA[The specified profile could not be found.]]></error></response>")]
    [InlineData("<profile><steamID>No id</steamID></profile>")]
    public void ErrorsAndGarbageGiveNoProfile(string xml) =>
        Assert.Null(SteamProfileApi.ParseCommunityXml(xml, ProfileXml.SteamId));

    [Fact]
    public void ExternalEntitiesAndDtdsAreNeverResolved()
    {
        const string xxe = """
            <?xml version="1.0"?>
            <!DOCTYPE profile [<!ENTITY x SYSTEM "file:///C:/Windows/win.ini">]>
            <profile><steamID64>76561198000000001</steamID64><steamID>&x;</steamID></profile>
            """;

        Assert.Null(SteamProfileApi.ParseCommunityXml(xxe, ProfileXml.SteamId));
    }

    [Fact]
    public async Task LookupWithoutAKeyUsesOnlyThePublicProfile()
    {
        var handler = new RecordingHandler(_ => RecordingHandler.Text(ProfileXml.Sample()));

        var lookup = await new SteamProfileApi(new HttpClient(handler)).LookupAsync(null, ProfileXml.SteamId);

        Assert.Equal("Kowalski", lookup.Profile!.Name);
        Assert.Equal("xml", lookup.Source);
        var call = Assert.Single(handler.Calls);
        Assert.Equal("steamcommunity.com", call.Uri.Host);
        Assert.Equal("/profiles/76561198000000001/", call.Uri.AbsolutePath);
        Assert.Equal("?xml=1", call.Uri.Query);
    }

    [Fact]
    public async Task LookupPrefersTheWebApiAndSkipsTheXmlWhenItWorks()
    {
        const string key = "0123456789ABCDEF0123456789ABCDEF";
        var handler = new RecordingHandler(_ => StubHandler.Json(
            """{"response":{"players":[{"steamid":"76561198000000001","personaname":"FromApi","avatarfull":"https://avatars.steamstatic.com/a.jpg"}]}}"""));

        var lookup = await new SteamProfileApi(new HttpClient(handler)).LookupAsync(key, ProfileXml.SteamId);

        Assert.Equal("FromApi", lookup.Profile!.Name);
        Assert.Equal("api", lookup.Source);
        Assert.Single(handler.Calls);
    }

    [Fact]
    public async Task LookupFallsBackToTheXmlWhenTheApiRefusesTheKey()
    {
        const string key = "0123456789ABCDEF0123456789ABCDEF";
        var handler = new RecordingHandler(request => request.RequestUri!.AbsolutePath.Contains("/profiles/")
            ? RecordingHandler.Text(ProfileXml.Sample())
            : StubHandler.Json("{}", HttpStatusCode.Forbidden));

        var lookup = await new SteamProfileApi(new HttpClient(handler)).LookupAsync(key, ProfileXml.SteamId);

        Assert.Equal("Kowalski", lookup.Profile!.Name);
        Assert.Equal("xml", lookup.Source);
        Assert.Contains("HTTP 403", lookup.Failure);
        Assert.DoesNotContain(key, lookup.Failure);
    }

    [Fact]
    public async Task FailureTextNeverHoldsTheKeyOrAUrl()
    {
        const string key = "0123456789ABCDEF0123456789ABCDEF";
        var handler = new RecordingHandler(_ => throw new HttpRequestException("failed for https://api.steampowered.com/?key=" + key));

        var lookup = await new SteamProfileApi(new HttpClient(handler)).LookupAsync(key, ProfileXml.SteamId);

        Assert.Null(lookup.Profile);
        Assert.NotNull(lookup.Failure);
        Assert.DoesNotContain(key, lookup.Failure);
        Assert.DoesNotContain("http", lookup.Failure, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class SteamKeyFromLoggerTests
{
    private const string LoggerKey = "FEDCBA9876543210FEDCBA9876543210";

    private static SteamKeyProvider Provider(BridgeFixture bridge, string? configured = null, TimeProvider? time = null) =>
        new(Options.Create(new SteamWebOptions
        {
            ApiKey = configured,
            BridgeInfoPath = bridge.InfoPath,
            SecretsPath = Path.Combine(Path.GetTempPath(), "aimdna-none-" + Guid.NewGuid().ToString("N") + ".bin")
        }), time);

    [Fact]
    public async Task WithoutAKeyOfItsOwnTheWebAsksTheLoggerOverTheBridge()
    {
        using var bridge = new BridgeFixture();
        bridge.Handler.ApiKey = LoggerKey;
        bridge.StartServer();

        Assert.Equal(LoggerKey, await Provider(bridge).ResolveAsync());
    }

    [Fact]
    public async Task ConfiguredKeyWinsAndTheLoggerIsNotAsked()
    {
        using var bridge = new BridgeFixture();
        bridge.Handler.ApiKey = LoggerKey;
        bridge.StartServer();

        var key = await Provider(bridge, configured: "0123456789ABCDEF0123456789ABCDEF").ResolveAsync();

        Assert.Equal("0123456789ABCDEF0123456789ABCDEF", key);
        Assert.Equal(0, bridge.Handler.ApiKeyCalls);
    }

    [Fact]
    public async Task KeyFromTheLoggerIsCachedForAWhileAndThenAskedAgain()
    {
        using var bridge = new BridgeFixture();
        bridge.Handler.ApiKey = LoggerKey;
        bridge.StartServer();
        var clock = new FixedTimeProvider(OpenIdSamples.Now);
        var provider = Provider(bridge, time: clock);

        await provider.ResolveAsync();
        await provider.ResolveAsync();
        Assert.Equal(1, bridge.Handler.ApiKeyCalls);

        clock.Advance(TimeSpan.FromMinutes(11));
        await provider.ResolveAsync();
        Assert.Equal(2, bridge.Handler.ApiKeyCalls);
    }

    [Fact]
    public async Task InvalidateMakesTheNextCallAskTheLoggerAgain()
    {
        using var bridge = new BridgeFixture();
        bridge.Handler.ApiKey = LoggerKey;
        bridge.StartServer();
        var provider = Provider(bridge);

        await provider.ResolveAsync();
        provider.Invalidate();
        await provider.ResolveAsync();

        Assert.Equal(2, bridge.Handler.ApiKeyCalls);
    }

    [Fact]
    public async Task LoggerWithoutAKeyOrNoLoggerAtAllMeansNoKey()
    {
        using var running = new BridgeFixture();
        running.StartServer();
        using var absent = new BridgeFixture();

        Assert.Null(await Provider(running).ResolveAsync());
        Assert.Null(await Provider(absent).ResolveAsync());
    }

    [Fact]
    public async Task WhenTheLoggerIsNotRunningItsStoreFileIsTheLastResort()
    {
        using var absent = new BridgeFixture();
        var secrets = Path.Combine(Path.GetTempPath(), "aimdna-keys-" + Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            new SecretStore(secrets).Set(SecretKeys.SteamApiKey, LoggerKey);
            var provider = new SteamKeyProvider(Options.Create(new SteamWebOptions { BridgeInfoPath = absent.InfoPath, SecretsPath = secrets }));

            Assert.Equal(LoggerKey, await provider.ResolveAsync());
        }
        finally
        {
            File.Delete(secrets);
        }
    }
}

public sealed class SteamProfileServiceTests
{
    private const string LoggerKey = "FEDCBA9876543210FEDCBA9876543210";

    private sealed class Rig : IDisposable
    {
        public Rig(Func<HttpRequestMessage, HttpResponseMessage> respond, string? loggerKey = LoggerKey)
        {
            Bridge = new BridgeFixture();
            Bridge.Handler.ApiKey = loggerKey;
            Bridge.StartServer();
            Handler = new RecordingHandler(respond);
            Clock = new FixedTimeProvider(OpenIdSamples.Now);
            Keys = new SteamKeyProvider(Options.Create(new SteamWebOptions
            {
                BridgeInfoPath = Bridge.InfoPath,
                SecretsPath = Path.Combine(Path.GetTempPath(), "aimdna-none-" + Guid.NewGuid().ToString("N") + ".bin")
            }), Clock);
            Service = new SteamProfileService(new SteamProfileApi(new HttpClient(Handler)), Keys, Log, Clock);
        }

        public BridgeFixture Bridge { get; }

        public RecordingHandler Handler { get; }

        public FixedTimeProvider Clock { get; }

        public SteamKeyProvider Keys { get; }

        public ListLogger<SteamProfileService> Log { get; } = new();

        public SteamProfileService Service { get; }

        public int ApiCalls => Handler.Calls.Count(c => c.Uri.AbsolutePath.Contains("GetPlayerSummaries"));

        public int XmlCalls => Handler.Calls.Count(c => c.Uri.AbsolutePath.Contains("/profiles/"));

        public void Dispose() => Bridge.Dispose();
    }

    private static HttpResponseMessage ApiOk(HttpRequestMessage request) =>
        request.RequestUri!.AbsolutePath.Contains("GetPlayerSummaries")
            ? StubHandler.Json("""{"response":{"players":[{"steamid":"76561198000000001","personaname":"FromApi","avatarfull":"https://avatars.steamstatic.com/a.jpg"}]}}""")
            : RecordingHandler.Text(ProfileXml.Sample(), HttpStatusCode.OK);

    [Fact]
    public async Task KeyOnlyKnownToTheLoggerIsEnoughToGetTheNickAndAvatar()
    {
        using var rig = new Rig(ApiOk);

        var profile = await rig.Service.GetAsync(ProfileXml.SteamId);

        Assert.Equal("FromApi", profile.Name);
        Assert.Equal("https://avatars.steamstatic.com/a.jpg", profile.AvatarUrl);
        Assert.Contains(LoggerKey, rig.Handler.Calls.Single().Uri.Query);
        Assert.Equal(0, rig.XmlCalls);
    }

    [Fact]
    public async Task NoKeyAnywhereStillGivesNickAndAvatarFromThePublicProfile()
    {
        using var rig = new Rig(ApiOk, loggerKey: null);

        var profile = await rig.Service.GetAsync(ProfileXml.SteamId);

        Assert.Equal("Kowalski", profile.Name);
        Assert.NotNull(profile.AvatarUrl);
        Assert.Equal(0, rig.ApiCalls);
        Assert.Equal(1, rig.XmlCalls);
    }

    [Fact]
    public async Task RefusedKeyFallsBackToTheXmlAndIsForgottenSoTheNextLookupAsksTheLoggerAgain()
    {
        using var rig = new Rig(request => request.RequestUri!.AbsolutePath.Contains("GetPlayerSummaries")
            ? StubHandler.Json("{}", HttpStatusCode.Forbidden)
            : RecordingHandler.Text(ProfileXml.Sample()));

        var first = await rig.Service.GetAsync(ProfileXml.SteamId);
        Assert.Equal("Kowalski", first.Name);
        Assert.Equal(1, rig.Bridge.Handler.ApiKeyCalls);

        rig.Clock.Advance(TimeSpan.FromHours(7));
        await rig.Service.GetAsync(ProfileXml.SteamId);

        Assert.Equal(2, rig.Bridge.Handler.ApiKeyCalls);
    }

    [Fact]
    public async Task FoundProfilesAreCachedForHours()
    {
        using var rig = new Rig(ApiOk);

        await rig.Service.GetAsync(ProfileXml.SteamId);
        await rig.Service.GetAsync(ProfileXml.SteamId);
        rig.Clock.Advance(TimeSpan.FromHours(5));
        await rig.Service.GetAsync(ProfileXml.SteamId);
        Assert.Equal(1, rig.ApiCalls);

        rig.Clock.Advance(TimeSpan.FromHours(2));
        await rig.Service.GetAsync(ProfileXml.SteamId);
        Assert.Equal(2, rig.ApiCalls);
    }

    [Fact]
    public async Task FailuresShowTheSteamIdAndAreRetriedAfterAShortPause()
    {
        using var rig = new Rig(_ => StubHandler.Json("{}", HttpStatusCode.ServiceUnavailable));

        var first = await rig.Service.GetAsync(ProfileXml.SteamId);
        var callsAfterFirst = rig.Handler.Calls.Count;
        await rig.Service.GetAsync(ProfileXml.SteamId);

        Assert.Equal("76561198000000001", first.Name);
        Assert.Null(first.AvatarUrl);
        Assert.Equal(callsAfterFirst, rig.Handler.Calls.Count);

        rig.Clock.Advance(TimeSpan.FromMinutes(3));
        await rig.Service.GetAsync(ProfileXml.SteamId);
        Assert.True(rig.Handler.Calls.Count > callsAfterFirst);
    }

    [Fact]
    public async Task ProfileFoundEarlierSurvivesALaterFailure()
    {
        var up = true;
        using var rig = new Rig(request => up ? ApiOk(request) : StubHandler.Json("{}", HttpStatusCode.ServiceUnavailable));

        await rig.Service.GetAsync(ProfileXml.SteamId);
        up = false;
        rig.Clock.Advance(TimeSpan.FromHours(7));
        var later = await rig.Service.GetAsync(ProfileXml.SteamId);

        Assert.Equal("FromApi", later.Name);
    }

    [Fact]
    public async Task FailuresAreLoggedWithoutTheKeyOrAnyUrl()
    {
        using var rig = new Rig(_ => throw new HttpRequestException("boom https://api.steampowered.com/x?key=" + LoggerKey));

        await rig.Service.GetAsync(ProfileXml.SteamId);

        var log = string.Join("\n", rig.Log.Messages);
        Assert.NotEmpty(rig.Log.Messages);
        Assert.Contains("76561198000000001", log);
        Assert.DoesNotContain(LoggerKey, log);
        Assert.DoesNotContain("http", log, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RefusedKeyIsLoggedAsAWarningThatTheXmlWasUsed()
    {
        using var rig = new Rig(request => request.RequestUri!.AbsolutePath.Contains("GetPlayerSummaries")
            ? StubHandler.Json("{}", HttpStatusCode.Forbidden)
            : RecordingHandler.Text(ProfileXml.Sample()));

        await rig.Service.GetAsync(ProfileXml.SteamId);

        var log = Assert.Single(rig.Log.Messages);
        Assert.Contains("HTTP 403", log);
        Assert.Contains("publicznego profilu XML", log);
        Assert.DoesNotContain(LoggerKey, log);
    }
}
