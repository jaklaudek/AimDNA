using System.Net;
using System.Text;
using Microsoft.Extensions.Options;
using AimDNA.Ingest;
using AimDNA.Starter.Web;

namespace AimDNA.Starter.Tests;

internal sealed class FixedTimeProvider : TimeProvider
{
    private DateTimeOffset _now;

    public FixedTimeProvider(DateTimeOffset now)
    {
        _now = now;
    }

    public void Advance(TimeSpan by) => _now += by;

    public override DateTimeOffset GetUtcNow() => _now;
}

/// <summary>Records every request (including the form body) and answers with a canned response.</summary>
internal sealed class RecordingHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

    public RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        _respond = respond;
    }

    public List<(HttpMethod Method, Uri Uri, string Body)> Calls { get; } = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        lock (Calls)
        {
            Calls.Add((request.Method, request.RequestUri!, body));
        }

        return _respond(request);
    }

    public static HttpResponseMessage Text(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "text/plain") };
}

internal static class OpenIdSamples
{
    public const ulong SteamId = 76561198000000001UL;
    public const string Origin = "http://localhost:5013";
    public const string State = "state-token-123";

    public static readonly DateTimeOffset Now = new(2026, 11, 3, 17, 50, 0, TimeSpan.Zero);

    public static string ReturnTo => SteamAuthService.ReturnTo(Origin, State);

    public static string Nonce(DateTimeOffset when, string suffix = "AbCd1234") =>
        when.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'") + suffix;

    public static Dictionary<string, string> Assertion(
        ulong steamId = SteamId,
        string? endpoint = null,
        string? nonce = null,
        string? returnTo = null,
        string? claimedHost = null)
    {
        endpoint ??= SteamOpenId.DefaultEndpoint;
        var claimed = (claimedHost ?? new Uri(endpoint).GetLeftPart(UriPartial.Authority)) + "/openid/id/" + steamId;
        return new Dictionary<string, string>
        {
            ["openid.ns"] = "http://specs.openid.net/auth/2.0",
            ["openid.mode"] = "id_res",
            ["openid.op_endpoint"] = endpoint,
            ["openid.claimed_id"] = claimed,
            ["openid.identity"] = claimed,
            ["openid.return_to"] = returnTo ?? ReturnTo,
            ["openid.response_nonce"] = nonce ?? Nonce(Now),
            ["openid.assoc_handle"] = "1234567890",
            ["openid.signed"] = "signed,op_endpoint,claimed_id,identity,return_to,response_nonce,assoc_handle",
            ["openid.sig"] = "c2ln"
        };
    }

    public static RecordingHandler SteamAnswers(bool valid = true) =>
        new(_ => RecordingHandler.Text("ns:http://specs.openid.net/auth/2.0\nis_valid:" + (valid ? "true" : "false") + "\n"));

    public static SteamOpenId Verifier(RecordingHandler handler, string? endpoint = null, FixedTimeProvider? clock = null) =>
        new(new HttpClient(handler), endpoint, clock ?? new FixedTimeProvider(Now));
}

public sealed class SteamOpenIdTests
{
    [Fact]
    public void LoginUrlAsksSteamForAnIdentifierSelectAssertionBackToOurCallback()
    {
        var url = OpenIdSamples.Verifier(OpenIdSamples.SteamAnswers()).BuildLoginUrl(OpenIdSamples.ReturnTo, OpenIdSamples.Origin + "/");

        var uri = new Uri(url);
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        Assert.Equal("steamcommunity.com", uri.Host);
        Assert.Equal("/openid/login", uri.AbsolutePath);
        Assert.Equal("http://specs.openid.net/auth/2.0", query["openid.ns"]);
        Assert.Equal("checkid_setup", query["openid.mode"]);
        Assert.Equal(OpenIdSamples.ReturnTo, query["openid.return_to"]);
        Assert.Equal(OpenIdSamples.Origin + "/", query["openid.realm"]);
        Assert.Equal("http://specs.openid.net/auth/2.0/identifier_select", query["openid.identity"]);
        Assert.Equal("http://specs.openid.net/auth/2.0/identifier_select", query["openid.claimed_id"]);
    }

    [Fact]
    public async Task ValidAssertionYieldsTheSteamIdAfterSteamConfirmsIt()
    {
        var handler = OpenIdSamples.SteamAnswers();

        var result = await OpenIdSamples.Verifier(handler).VerifyAsync(OpenIdSamples.Assertion(), OpenIdSamples.ReturnTo);

        Assert.True(result.Success);
        Assert.Equal(OpenIdSamples.SteamId, result.SteamId);
        var call = Assert.Single(handler.Calls);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal(SteamOpenId.DefaultEndpoint, call.Uri.ToString());
    }

    [Fact]
    public async Task SteamIsAskedToCheckExactlyWhatItSignedWithOnlyTheModeChanged()
    {
        var handler = OpenIdSamples.SteamAnswers();
        var assertion = OpenIdSamples.Assertion();

        await OpenIdSamples.Verifier(handler).VerifyAsync(assertion, OpenIdSamples.ReturnTo);

        var posted = System.Web.HttpUtility.ParseQueryString(Assert.Single(handler.Calls).Body);
        Assert.Equal("check_authentication", posted["openid.mode"]);
        foreach (var (key, value) in assertion.Where(p => p.Key != "openid.mode"))
        {
            Assert.Equal(value, posted[key]);
        }

        Assert.Equal(assertion.Count, posted.Count);
    }

    [Fact]
    public async Task SteamSayingInvalidRejectsTheLogin()
    {
        var result = await OpenIdSamples.Verifier(OpenIdSamples.SteamAnswers(valid: false))
            .VerifyAsync(OpenIdSamples.Assertion(), OpenIdSamples.ReturnTo);

        Assert.False(result.Success);
        Assert.Equal(0UL, result.SteamId);
    }

    [Fact]
    public async Task SteamHttpErrorRejectsTheLogin()
    {
        var handler = new RecordingHandler(_ => RecordingHandler.Text("boom", HttpStatusCode.InternalServerError));

        var result = await OpenIdSamples.Verifier(handler).VerifyAsync(OpenIdSamples.Assertion(), OpenIdSamples.ReturnTo);

        Assert.False(result.Success);
    }

    [Fact]
    public async Task NetworkFailureRejectsTheLoginWithoutThrowing()
    {
        var handler = new RecordingHandler(_ => throw new HttpRequestException("offline"));

        var result = await OpenIdSamples.Verifier(handler).VerifyAsync(OpenIdSamples.Assertion(), OpenIdSamples.ReturnTo);

        Assert.False(result.Success);
        Assert.DoesNotContain("offline", result.Error);
    }

    [Fact]
    public async Task CancelledLoginIsReportedAsCancelled()
    {
        var assertion = new Dictionary<string, string>
        {
            ["openid.ns"] = "http://specs.openid.net/auth/2.0",
            ["openid.mode"] = "cancel"
        };
        var handler = OpenIdSamples.SteamAnswers();

        var result = await OpenIdSamples.Verifier(handler).VerifyAsync(assertion, OpenIdSamples.ReturnTo);

        Assert.False(result.Success);
        Assert.True(result.Cancelled);
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task ReturnToThatDiffersFromTheRequestedOneIsRejectedWithoutAskingSteam()
    {
        var handler = OpenIdSamples.SteamAnswers();
        var assertion = OpenIdSamples.Assertion(returnTo: SteamAuthService.ReturnTo(OpenIdSamples.Origin, "someone-elses-state"));

        var result = await OpenIdSamples.Verifier(handler).VerifyAsync(assertion, OpenIdSamples.ReturnTo);

        Assert.False(result.Success);
        Assert.Empty(handler.Calls);
    }

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("http://steamcommunity.com")]
    [InlineData("https://steamcommunity.com.evil.example")]
    public async Task ClaimedIdentityFromAnotherHostIsRejected(string host)
    {
        var handler = OpenIdSamples.SteamAnswers();

        var result = await OpenIdSamples.Verifier(handler)
            .VerifyAsync(OpenIdSamples.Assertion(claimedHost: host), OpenIdSamples.ReturnTo);

        Assert.False(result.Success);
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task IdentityMustEqualClaimedId()
    {
        var assertion = OpenIdSamples.Assertion();
        assertion["openid.identity"] = "https://steamcommunity.com/openid/id/76561198000000002";

        var result = await OpenIdSamples.Verifier(OpenIdSamples.SteamAnswers()).VerifyAsync(assertion, OpenIdSamples.ReturnTo);

        Assert.False(result.Success);
    }

    [Theory]
    [InlineData("123")]
    [InlineData("1234567890123456789")]
    [InlineData("76561198000000001abc")]
    [InlineData("12345678901234567")]
    public async Task ClaimedIdThatIsNotASteamId64IsRejected(string tail)
    {
        var assertion = OpenIdSamples.Assertion();
        assertion["openid.claimed_id"] = assertion["openid.identity"] = "https://steamcommunity.com/openid/id/" + tail;

        var result = await OpenIdSamples.Verifier(OpenIdSamples.SteamAnswers()).VerifyAsync(assertion, OpenIdSamples.ReturnTo);

        Assert.False(result.Success);
    }

    [Fact]
    public async Task AssertionFromAnotherProviderIsRejected()
    {
        var assertion = OpenIdSamples.Assertion();
        assertion["openid.op_endpoint"] = "https://evil.example/openid/login";

        var result = await OpenIdSamples.Verifier(OpenIdSamples.SteamAnswers()).VerifyAsync(assertion, OpenIdSamples.ReturnTo);

        Assert.False(result.Success);
    }

    [Theory]
    [InlineData("return_to")]
    [InlineData("claimed_id")]
    [InlineData("response_nonce")]
    [InlineData("op_endpoint")]
    public async Task AssertionThatDoesNotSignAnEssentialFieldIsRejected(string field)
    {
        var assertion = OpenIdSamples.Assertion();
        assertion["openid.signed"] = string.Join(",", assertion["openid.signed"].Split(',').Where(f => f != field));

        var result = await OpenIdSamples.Verifier(OpenIdSamples.SteamAnswers()).VerifyAsync(assertion, OpenIdSamples.ReturnTo);

        Assert.False(result.Success);
    }

    [Fact]
    public async Task MissingSignatureIsRejected()
    {
        var assertion = OpenIdSamples.Assertion();
        assertion.Remove("openid.sig");

        var result = await OpenIdSamples.Verifier(OpenIdSamples.SteamAnswers()).VerifyAsync(assertion, OpenIdSamples.ReturnTo);

        Assert.False(result.Success);
    }

    [Fact]
    public async Task WrongNamespaceOrModeIsRejected()
    {
        var wrongNs = OpenIdSamples.Assertion();
        wrongNs["openid.ns"] = "http://openid.net/signon/1.1";
        var wrongMode = OpenIdSamples.Assertion();
        wrongMode["openid.mode"] = "setup_needed";

        var verifier = OpenIdSamples.Verifier(OpenIdSamples.SteamAnswers());

        Assert.False((await verifier.VerifyAsync(wrongNs, OpenIdSamples.ReturnTo)).Success);
        Assert.False((await verifier.VerifyAsync(wrongMode, OpenIdSamples.ReturnTo)).Success);
    }

    [Fact]
    public async Task ExpiredNonceIsRejectedAndFutureNonceToo()
    {
        var handler = OpenIdSamples.SteamAnswers();
        var verifier = OpenIdSamples.Verifier(handler);
        var old = OpenIdSamples.Assertion(nonce: OpenIdSamples.Nonce(OpenIdSamples.Now - TimeSpan.FromMinutes(11)));
        var future = OpenIdSamples.Assertion(nonce: OpenIdSamples.Nonce(OpenIdSamples.Now + TimeSpan.FromMinutes(6)));
        var garbage = OpenIdSamples.Assertion(nonce: "not-a-timestamp-at-all");

        Assert.False((await verifier.VerifyAsync(old, OpenIdSamples.ReturnTo)).Success);
        Assert.False((await verifier.VerifyAsync(future, OpenIdSamples.ReturnTo)).Success);
        Assert.False((await verifier.VerifyAsync(garbage, OpenIdSamples.ReturnTo)).Success);
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task ReplayedAssertionIsRejectedEvenIfSteamWouldConfirmItAgain()
    {
        var verifier = OpenIdSamples.Verifier(OpenIdSamples.SteamAnswers());
        var assertion = OpenIdSamples.Assertion();

        var first = await verifier.VerifyAsync(assertion, OpenIdSamples.ReturnTo);
        var second = await verifier.VerifyAsync(assertion, OpenIdSamples.ReturnTo);

        Assert.True(first.Success);
        Assert.False(second.Success);
    }

    [Fact]
    public async Task NonceMemoryIsReleasedAfterTheWindow()
    {
        var clock = new FixedTimeProvider(OpenIdSamples.Now);
        var verifier = OpenIdSamples.Verifier(OpenIdSamples.SteamAnswers(), clock: clock);
        var nonce = OpenIdSamples.Nonce(OpenIdSamples.Now);

        Assert.True((await verifier.VerifyAsync(OpenIdSamples.Assertion(nonce: nonce), OpenIdSamples.ReturnTo)).Success);
        clock.Advance(TimeSpan.FromMinutes(20));
        Assert.True((await verifier.VerifyAsync(OpenIdSamples.Assertion(nonce: OpenIdSamples.Nonce(clock.GetUtcNow(), "Other")), OpenIdSamples.ReturnTo)).Success);
    }

    [Fact]
    public async Task CustomEndpointAcceptsIdentitiesFromItsOwnHostOnly()
    {
        const string endpoint = "http://127.0.0.1:5999/openid/login";
        var handler = OpenIdSamples.SteamAnswers();
        var verifier = OpenIdSamples.Verifier(handler, endpoint);

        var good = await verifier.VerifyAsync(OpenIdSamples.Assertion(endpoint: endpoint), OpenIdSamples.ReturnTo);
        var wrong = await verifier.VerifyAsync(
            OpenIdSamples.Assertion(endpoint: endpoint, claimedHost: "https://steamcommunity.com", nonce: OpenIdSamples.Nonce(OpenIdSamples.Now, "Zz")),
            OpenIdSamples.ReturnTo);

        Assert.True(good.Success);
        Assert.False(wrong.Success);
        Assert.Equal(endpoint, Assert.Single(handler.Calls).Uri.ToString());
    }
}

public sealed class SteamProfileApiTests
{
    private const string Key = "0123456789ABCDEF0123456789ABCDEF";

    private static string Body(string avatar = "https://avatars.steamstatic.com/abc_full.jpg", string name = "Kowalski", string profile = "https://steamcommunity.com/id/kowalski/") =>
        $$"""{"response":{"players":[{"steamid":"76561198000000001","personaname":"{{name}}","avatarfull":"{{avatar}}","profileurl":"{{profile}}"}] } }""";

    [Fact]
    public async Task ReadsNickAvatarAndProfileLink()
    {
        var handler = new RecordingHandler(_ => StubHandler.Json(Body()));

        var profile = await new SteamProfileApi(new HttpClient(handler)).GetAsync(Key, OpenIdSamples.SteamId);

        Assert.NotNull(profile);
        Assert.Equal("Kowalski", profile!.Name);
        Assert.Equal("https://avatars.steamstatic.com/abc_full.jpg", profile.AvatarUrl);
        Assert.Equal("https://steamcommunity.com/id/kowalski/", profile.ProfileUrl);
        var call = Assert.Single(handler.Calls);
        Assert.Contains("steamids=76561198000000001", call.Uri.Query);
    }

    [Fact]
    public async Task WithoutAKeyNothingIsSent()
    {
        var handler = new RecordingHandler(_ => StubHandler.Json(Body()));

        var profile = await new SteamProfileApi(new HttpClient(handler)).GetAsync(null, OpenIdSamples.SteamId);

        Assert.Null(profile);
        Assert.Empty(handler.Calls);
    }

    [Theory]
    [InlineData("http://avatars.steamstatic.com/a.jpg")]
    [InlineData("https://evil.example/a.jpg")]
    [InlineData("javascript:alert(1)")]
    public async Task AvatarFromOutsideSteamsCdnIsDropped(string avatar)
    {
        var handler = new RecordingHandler(_ => StubHandler.Json(Body(avatar: avatar)));

        var profile = await new SteamProfileApi(new HttpClient(handler)).GetAsync(Key, OpenIdSamples.SteamId);

        Assert.NotNull(profile);
        Assert.Null(profile!.AvatarUrl);
    }

    [Fact]
    public async Task ProfileLinkOutsideSteamCommunityIsDropped()
    {
        var handler = new RecordingHandler(_ => StubHandler.Json(Body(profile: "https://evil.example/x")));

        var profile = await new SteamProfileApi(new HttpClient(handler)).GetAsync(Key, OpenIdSamples.SteamId);

        Assert.Null(profile!.ProfileUrl);
    }

    [Fact]
    public async Task ControlCharactersAndLengthAreCleanedFromTheNick()
    {
        var longName = new string('a', 100);
        var handler = new RecordingHandler(_ => StubHandler.Json(Body(name: "Ala\\u0007\\nBob")));
        var clean = await new SteamProfileApi(new HttpClient(handler)).GetAsync(Key, OpenIdSamples.SteamId);
        var handlerLong = new RecordingHandler(_ => StubHandler.Json(Body(name: longName)));
        var truncated = await new SteamProfileApi(new HttpClient(handlerLong)).GetAsync(Key, OpenIdSamples.SteamId);

        Assert.Equal("AlaBob", clean!.Name);
        Assert.Equal(64, truncated!.Name.Length);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task HttpErrorsYieldNull(HttpStatusCode status)
    {
        var handler = new RecordingHandler(_ => StubHandler.Json("{}", status));

        Assert.Null(await new SteamProfileApi(new HttpClient(handler)).GetAsync(Key, OpenIdSamples.SteamId));
    }

    [Fact]
    public async Task BrokenJsonOrNetworkFailureYieldNull()
    {
        var broken = new RecordingHandler(_ => StubHandler.Json("<html>"));
        var offline = new RecordingHandler(_ => throw new HttpRequestException("offline"));

        Assert.Null(await new SteamProfileApi(new HttpClient(broken)).GetAsync(Key, OpenIdSamples.SteamId));
        Assert.Null(await new SteamProfileApi(new HttpClient(offline)).GetAsync(Key, OpenIdSamples.SteamId));
    }

    [Fact]
    public async Task ProfileOfAnotherSteamIdIsIgnored()
    {
        var handler = new RecordingHandler(_ => StubHandler.Json(Body()));

        Assert.Null(await new SteamProfileApi(new HttpClient(handler)).GetAsync(Key, 76561198000000099UL));
    }
}

public sealed class SteamInputValidationTests
{
    [Theory]
    [InlineData("76561198000000001", true)]
    [InlineData(" 76561198000000001 ", true)]
    [InlineData("76561197960265728", true)]
    [InlineData("76561202255233023", true)]
    [InlineData("76561197960265727", false)]
    [InlineData("76561202255233024", false)]
    [InlineData("7656119800000000", false)]
    [InlineData("765611980000000011", false)]
    [InlineData("7656119800000000x", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void SteamId64IsSeventeenDigitsInTheIndividualRange(string? text, bool valid)
    {
        Assert.Equal(valid, SteamInputs.TryParseSteamId64(text, out var id));
        Assert.Equal(valid, id != 0);
    }

    [Theory]
    [InlineData("ABCD-EFGHI-JKLM", "ABCD-EFGHI-JKLM")]
    [InlineData("  abcd-efghi-jklm ", "ABCD-EFGHI-JKLM")]
    [InlineData("A1B2-C3D4E-5F6G", "A1B2-C3D4E-5F6G")]
    [InlineData("ABCDEFGHIJKLM", null)]
    [InlineData("ABC-EFGHI-JKLM", null)]
    [InlineData("ABCD-EFGHI-JKLMN", null)]
    [InlineData("ABCD_EFGHI_JKLM", null)]
    [InlineData("ABCD-EFGH!-JKLM", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void AuthCodeIsFourFiveFourLettersAndDigits(string? text, string? expected) =>
        Assert.Equal(expected, SteamInputs.NormalizeAuthCode(text));

    [Theory]
    [InlineData("0123456789ABCDEF0123456789ABCDEF", true)]
    [InlineData("0123456789abcdef0123456789abcdef", true)]
    [InlineData("0123456789ABCDEF", false)]
    [InlineData("ZZZZ456789ABCDEF0123456789ABCDEF", false)]
    [InlineData("", false)]
    public void ApiKeyIs32HexCharacters(string text, bool valid) =>
        Assert.Equal(valid, SteamInputs.NormalizeApiKey(text) is not null);

    [Fact]
    public void EverythingValidProducesNormalizedValues()
    {
        var result = SteamInputValidator.Validate("76561198000000001", "abcd-efghi-jklm", SampleCodes.Premier);

        Assert.True(result.IsValid);
        Assert.Equal(76561198000000001UL, result.SteamId);
        Assert.Equal("ABCD-EFGHI-JKLM", result.AuthCode);
        Assert.Equal(SampleCodes.Premier, result.ShareCode);
    }

    [Fact]
    public void EachBadFieldGetsItsOwnMessage()
    {
        var result = SteamInputValidator.Validate("123", "nope", "CSGO-nope");

        Assert.False(result.IsValid);
        Assert.Contains(InputValidation.SteamIdField, result.Errors.Keys);
        Assert.Contains(InputValidation.AuthCodeField, result.Errors.Keys);
        Assert.Contains(InputValidation.ShareCodeField, result.Errors.Keys);
        Assert.Null(result.AuthCode);
        Assert.Null(result.ShareCode);
    }

    [Fact]
    public void EmptyCodesAreErrorsUnlessTheLoggerAlreadyHasThem()
    {
        var strict = SteamInputValidator.Validate("76561198000000001", "", "");
        var lenient = SteamInputValidator.Validate("76561198000000001", "", "", allowEmptyAuthCode: true, allowEmptyShareCode: true);

        Assert.Equal(2, strict.Errors.Count);
        Assert.True(lenient.IsValid);
        Assert.Null(lenient.AuthCode);
        Assert.Null(lenient.ShareCode);
    }

    [Fact]
    public void AnEnteredBadCodeIsAnErrorEvenWhenEmptyIsAllowed()
    {
        var result = SteamInputValidator.Validate("76561198000000001", "bad", "bad", allowEmptyAuthCode: true, allowEmptyShareCode: true);

        Assert.Equal(2, result.Errors.Count);
    }
}

public sealed class SteamHelpLinkTests
{
    [Fact]
    public void DefaultLanguageIsPolish()
    {
        Assert.Equal(
            "https://help.steampowered.com/pl/wizard/HelpWithGameIssue/?appid=730&issueid=128&gamepad=0",
            SteamHelpLinks.AuthCodeUrl(null));
    }

    [Theory]
    [InlineData("en", "en")]
    [InlineData("DE", "de")]
    [InlineData("pl-PL", "pl")]
    [InlineData("en_US", "en")]
    [InlineData("xx", "pl")]
    [InlineData("../evil", "pl")]
    [InlineData("pl/../../x", "pl")]
    [InlineData("", "pl")]
    public void LanguageIsWhitelistedAndNeverInjectable(string? lang, string expected)
    {
        Assert.Equal(expected, SteamHelpLinks.NormalizeLanguage(lang));
        Assert.StartsWith($"https://help.steampowered.com/{expected}/wizard/", SteamHelpLinks.AuthCodeUrl(lang));
    }

    [Fact]
    public void UrlTargetsTheCs2AuthenticationCodeWizard()
    {
        var uri = new Uri(SteamHelpLinks.AuthCodeUrl("en"));

        Assert.Equal("help.steampowered.com", uri.Host);
        Assert.Equal("/en/wizard/HelpWithGameIssue/", uri.AbsolutePath);
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        Assert.Equal("730", query["appid"]);
        Assert.Equal("128", query["issueid"]);
        Assert.Equal("0", query["gamepad"]);
    }
}

public sealed class LocalUrlTests
{
    [Theory]
    [InlineData("/onboarding", "/onboarding")]
    [InlineData("/blazor?match=5", "/blazor?match=5")]
    [InlineData("//evil.example", "/onboarding")]
    [InlineData("/\\evil.example", "/onboarding")]
    [InlineData("https://evil.example", "/onboarding")]
    [InlineData("javascript:alert(1)", "/onboarding")]
    [InlineData("", "/onboarding")]
    [InlineData(null, "/onboarding")]
    [InlineData("/a\nb", "/onboarding")]
    public void OnlySiteRelativePathsSurvive(string? input, string expected) =>
        Assert.Equal(expected, LocalUrl.Normalize(input));
}

public sealed class SteamAuthServiceTests
{
    private const string AppKey = "0123456789ABCDEF0123456789ABCDEF";

    private static SteamKeyProvider Keys(string? key = AppKey, string? secretsPath = null) =>
        new(Options.Create(new SteamWebOptions
        {
            ApiKey = key,
            SecretsPath = secretsPath,
            BridgeInfoPath = Path.Combine(Path.GetTempPath(), "aimdna-nobridge-" + Guid.NewGuid().ToString("N") + ".json")
        }));

    private static SteamAuthService Service(RecordingHandler handler, SteamKeyProvider keys)
    {
        var http = new HttpClient(handler);
        return new SteamAuthService(
            new SteamOpenId(http, null, new FixedTimeProvider(OpenIdSamples.Now)),
            new SteamProfileService(new SteamProfileApi(http), keys, Microsoft.Extensions.Logging.Abstractions.NullLogger<SteamProfileService>.Instance));
    }

    private static RecordingHandler SteamAndApi() => new(request =>
        request.Method == HttpMethod.Post
            ? RecordingHandler.Text("is_valid:true\n")
            : StubHandler.Json("""{"response":{"players":[{"steamid":"76561198000000001","personaname":"Kowalski","avatarfull":"https://avatars.steamstatic.com/a.jpg","profileurl":"https://steamcommunity.com/id/k/"}]}}"""));

    [Fact]
    public async Task SuccessfulCallbackCarriesTheProfileFromSteam()
    {
        var handler = SteamAndApi();

        var outcome = await Service(handler, Keys()).CompleteAsync(
            OpenIdSamples.Assertion(), OpenIdSamples.Origin, OpenIdSamples.State, CancellationToken.None);

        Assert.True(outcome.Success);
        Assert.Equal("Kowalski", outcome.Profile!.Name);
        Assert.Equal(OpenIdSamples.SteamId, outcome.Profile.SteamId);
        Assert.Equal(2, handler.Calls.Count);
    }

    [Fact]
    public async Task WithoutAKeyOrAPublicProfileTheSteamIdIsTheDisplayName()
    {
        var handler = SteamAndApi();
        var secrets = Path.Combine(Path.GetTempPath(), "aimdna-nokey-" + Guid.NewGuid().ToString("N") + ".bin");

        var outcome = await Service(handler, Keys(key: null, secretsPath: secrets)).CompleteAsync(
            OpenIdSamples.Assertion(), OpenIdSamples.Origin, OpenIdSamples.State, CancellationToken.None);

        Assert.True(outcome.Success);
        Assert.Equal("76561198000000001", outcome.Profile!.Name);
        Assert.Null(outcome.Profile.AvatarUrl);
        Assert.DoesNotContain(handler.Calls, c => c.Uri.AbsolutePath.Contains("GetPlayerSummaries"));
    }

    [Fact]
    public async Task WithoutAKeyTheNickAndAvatarComeFromThePublicProfileXml()
    {
        var handler = new RecordingHandler(request =>
            request.Method == HttpMethod.Post
                ? RecordingHandler.Text("is_valid:true\n")
                : request.RequestUri!.AbsolutePath.Contains("/profiles/")
                    ? RecordingHandler.Text(ProfileXml.Sample("Kowalski"))
                    : StubHandler.Json("{}", HttpStatusCode.Forbidden));
        var secrets = Path.Combine(Path.GetTempPath(), "aimdna-nokey-" + Guid.NewGuid().ToString("N") + ".bin");

        var outcome = await Service(handler, Keys(key: null, secretsPath: secrets)).CompleteAsync(
            OpenIdSamples.Assertion(), OpenIdSamples.Origin, OpenIdSamples.State, CancellationToken.None);

        Assert.True(outcome.Success);
        Assert.Equal("Kowalski", outcome.Profile!.Name);
        Assert.Equal("https://avatars.fastly.steamstatic.com/abc_full.jpg", outcome.Profile.AvatarUrl);
        Assert.Equal("https://steamcommunity.com/profiles/76561198000000001", outcome.Profile.ProfileUrl);
    }

    [Fact]
    public async Task RejectedAssertionHasNoProfileAndALoginFailedCode()
    {
        var handler = new RecordingHandler(_ => RecordingHandler.Text("is_valid:false\n"));

        var outcome = await Service(handler, Keys()).CompleteAsync(
            OpenIdSamples.Assertion(), OpenIdSamples.Origin, OpenIdSamples.State, CancellationToken.None);

        Assert.False(outcome.Success);
        Assert.Equal("login_failed", outcome.ErrorCode);
        Assert.Null(outcome.Profile);
    }

    [Fact]
    public async Task CancelledAssertionHasTheCancelledCode()
    {
        var outcome = await Service(SteamAndApi(), Keys()).CompleteAsync(
            new Dictionary<string, string> { ["openid.ns"] = "http://specs.openid.net/auth/2.0", ["openid.mode"] = "cancel" },
            OpenIdSamples.Origin, OpenIdSamples.State, CancellationToken.None);

        Assert.Equal("cancelled", outcome.ErrorCode);
    }

    [Fact]
    public async Task StateFromAnotherLoginCannotCompleteThisOne()
    {
        var handler = SteamAndApi();

        var outcome = await Service(handler, Keys()).CompleteAsync(
            OpenIdSamples.Assertion(), OpenIdSamples.Origin, "different-state", CancellationToken.None);

        Assert.False(outcome.Success);
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public void PrincipalHoldsTheSteamIdNickAndAvatar()
    {
        var principal = SteamAuthService.CreatePrincipal(
            new SteamProfile(OpenIdSamples.SteamId, "Kowalski", "https://avatars.steamstatic.com/a.jpg", null));

        var restored = SteamClaims.ToProfile(principal);

        Assert.NotNull(restored);
        Assert.Equal(OpenIdSamples.SteamId, restored!.SteamId);
        Assert.Equal("Kowalski", restored.Name);
        Assert.Equal("https://avatars.steamstatic.com/a.jpg", restored.AvatarUrl);
        Assert.Null(SteamClaims.ToProfile(new System.Security.Claims.ClaimsPrincipal()));
    }

    [Fact]
    public void ApplicationKeyComesFromConfigurationBeforeTheLoggersStore()
    {
        var secrets = Path.Combine(Path.GetTempPath(), "aimdna-keys-" + Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            new SecretStore(secrets).Set(SecretKeys.SteamApiKey, "FEDCBA9876543210FEDCBA9876543210");

            Assert.Equal(AppKey, Keys(AppKey, secrets).Resolve());
            Assert.Equal("FEDCBA9876543210FEDCBA9876543210", Keys(null, secrets).Resolve());
            Assert.Equal("FEDCBA9876543210FEDCBA9876543210", Keys("not-a-key", secrets).Resolve());
            Assert.Null(Keys("not-a-key", secrets).ConfiguredKey);
        }
        finally
        {
            File.Delete(secrets);
        }
    }

    [Fact]
    public void NoKeyAnywhereResolvesToNull()
    {
        var secrets = Path.Combine(Path.GetTempPath(), "aimdna-empty-" + Guid.NewGuid().ToString("N") + ".bin");

        Assert.Null(Keys(null, secrets).Resolve());
    }
}

public sealed class LoggerLinkCodeTestTests
{
    private const string AppKey = "0123456789ABCDEF0123456789ABCDEF";
    private const string Auth = "ABCD-EFGHI-JKLM";

    private static LoggerLinkService Service(RecordingHandler handler, string? key = AppKey)
    {
        var options = Options.Create(new SteamWebOptions
        {
            ApiKey = key,
            SecretsPath = Path.Combine(Path.GetTempPath(), "aimdna-none-" + Guid.NewGuid().ToString("N") + ".bin"),
            BridgeInfoPath = Path.Combine(Path.GetTempPath(), "aimdna-nobridge-" + Guid.NewGuid().ToString("N") + ".json")
        });
        return new LoggerLinkService(options, new SteamKeyProvider(options), new FixedHttpClientFactory(handler));
    }

    private sealed class FixedHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    [Fact]
    public async Task NoNewMatchMeansTheCodesWork()
    {
        var handler = new RecordingHandler(_ => StubHandler.Json("{}", HttpStatusCode.Accepted));

        var result = await Service(handler).TestAsync(OpenIdSamples.SteamId, Auth, SampleCodes.Premier);

        Assert.True(result.Ok);
        var query = System.Web.HttpUtility.ParseQueryString(Assert.Single(handler.Calls).Uri.Query);
        Assert.Equal(AppKey, query["key"]);
        Assert.Equal("76561198000000001", query["steamid"]);
        Assert.Equal(Auth, query["steamidkey"]);
        Assert.Equal(SampleCodes.Premier, query["knowncode"]);
    }

    [Fact]
    public async Task NewerMatchAlsoMeansTheCodesWork()
    {
        var handler = new RecordingHandler(_ =>
            StubHandler.Json($$"""{"result":{"nextcode":"{{SampleCodes.CodeA}}"} }"""));

        var result = await Service(handler).TestAsync(OpenIdSamples.SteamId, Auth, SampleCodes.Premier);

        Assert.True(result.Ok);
        Assert.Contains("nowszy", result.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.PreconditionFailed, "ostatniego kodu")]
    [InlineData(HttpStatusCode.Forbidden, "Game Authentication Code")]
    [InlineData(HttpStatusCode.TooManyRequests, "ogranicza")]
    public async Task SteamRefusalsBecomeReadableErrors(HttpStatusCode status, string fragment)
    {
        var handler = new RecordingHandler(_ => StubHandler.Json("{}", status));

        var result = await Service(handler).TestAsync(OpenIdSamples.SteamId, Auth, SampleCodes.Premier);

        Assert.False(result.Ok);
        Assert.Contains(fragment, result.Message);
    }

    [Fact]
    public async Task MissingApplicationKeyIsExplainedWithoutCallingSteam()
    {
        var handler = new RecordingHandler(_ => StubHandler.Json("{}", HttpStatusCode.Accepted));

        var result = await Service(handler, key: null).TestAsync(OpenIdSamples.SteamId, Auth, SampleCodes.Premier);

        Assert.False(result.Ok);
        Assert.Contains("klucza", result.Message);
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task NetworkFailureNeverLeaksTheKeyOrTheCode()
    {
        var handler = new RecordingHandler(request => throw new HttpRequestException("failed " + request.RequestUri));

        var result = await Service(handler).TestAsync(OpenIdSamples.SteamId, Auth, SampleCodes.Premier);

        Assert.False(result.Ok);
        Assert.DoesNotContain(AppKey, result.Message);
        Assert.DoesNotContain(Auth, result.Message);
    }
}
