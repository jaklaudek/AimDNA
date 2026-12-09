using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using AimDNA.Ingest;

namespace AimDNA.Starter.Tests;

public sealed class WebFixture : WebApplicationFactory<global::Program>
{
    public const string AppKey = "0123456789ABCDEF0123456789ABCDEF";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "aimdna-web-" + Guid.NewGuid().ToString("N"));

    public WebFixture()
    {
        Directory.CreateDirectory(_dir);
        BridgeInfoPath = Path.Combine(_dir, "bridge.json");
        Handler = new RecordingHandler(Respond);
    }

    internal RecordingHandler Handler { get; }

    public string BridgeInfoPath { get; }

    public bool SteamConfirmsLogins { get; set; } = true;

    public string Nick { get; set; } = "Kowalski";

    private HttpResponseMessage Respond(HttpRequestMessage request)
    {
        if (request.Method == HttpMethod.Post)
        {
            return RecordingHandler.Text("ns:http://specs.openid.net/auth/2.0\nis_valid:" + (SteamConfirmsLogins ? "true" : "false") + "\n");
        }

        if (request.RequestUri!.AbsolutePath.Contains("GetPlayerSummaries", StringComparison.Ordinal))
        {
            return StubHandler.Json(
                $$"""{"response":{"players":[{"steamid":"76561198000000001","personaname":"{{Nick}}","avatarfull":"https://avatars.steamstatic.com/a_full.jpg","profileurl":"https://steamcommunity.com/id/kowalski/"}]} }""");
        }

        return StubHandler.Json("{}", HttpStatusCode.Accepted);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Steam:ApiKey"] = AppKey,
            ["Steam:BridgeInfoPath"] = BridgeInfoPath,
            ["Steam:SecretsPath"] = Path.Combine(_dir, "secrets.bin"),
            ["FeaturesDataDirectory"] = _dir,
            ["ReportsDirectory"] = _dir,
            ["DatabasePath"] = Path.Combine(_dir, "matches.db")
        }));
        builder.ConfigureTestServices(services =>
        {
            // SteamOpenId / SteamProfileApi / LoggerLinkService use named IHttpClientFactory client "steam".
            services.RemoveAll<IHttpClientFactory>();
            services.AddSingleton<IHttpClientFactory>(new RecordingHttpClientFactory(Handler));
        });
    }

    private sealed class RecordingHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            new(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(20) };
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            try
            {
                Directory.Delete(_dir, recursive: true);
            }
            catch (IOException)
            {
                // Temp folder cleanup is best effort.
            }
        }
    }
}

public sealed class SteamWebEndpointTests : IClassFixture<WebFixture>
{
    private readonly WebFixture _web;

    public SteamWebEndpointTests(WebFixture web)
    {
        _web = web;
        _web.SteamConfirmsLogins = true;
        _web.Nick = "Kowalski";
    }

    private HttpClient Client(string host = "localhost") => _web.CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        HandleCookies = false,
        BaseAddress = new Uri($"http://{host}")
    });

    private static Dictionary<string, string> CookiesFrom(HttpResponseMessage response)
    {
        var cookies = new Dictionary<string, string>();
        if (response.Headers.TryGetValues("Set-Cookie", out var values))
        {
            foreach (var header in values)
            {
                var pair = header.Split(';')[0];
                var eq = pair.IndexOf('=');
                if (eq > 0)
                {
                    cookies[pair[..eq]] = pair[(eq + 1)..];
                }
            }
        }

        return cookies;
    }

    private static HttpRequestMessage Get(string url, IDictionary<string, string>? cookies = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (cookies is { Count: > 0 })
        {
            request.Headers.Add("Cookie", string.Join("; ", cookies.Select(c => $"{c.Key}={c.Value}")));
        }

        return request;
    }

    private sealed record LoginStart(string Location, IDictionary<string, string> Cookies, string ReturnTo, string State);

    private async Task<LoginStart> StartLoginAsync(HttpClient client, string? returnUrl = null)
    {
        var url = "/auth/steam/login" + (returnUrl is null ? "" : "?returnUrl=" + Uri.EscapeDataString(returnUrl));
        var response = await client.SendAsync(Get(url));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location!.ToString();
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(location).Query);
        var returnTo = query["openid.return_to"]!;
        var state = System.Web.HttpUtility.ParseQueryString(new Uri(returnTo).Query)["state"]!;
        return new LoginStart(location, CookiesFrom(response), returnTo, state);
    }

    private static string CallbackUrl(LoginStart start, Dictionary<string, string> assertion)
    {
        var path = new Uri(start.ReturnTo).PathAndQuery;
        return path + "&" + string.Join("&", assertion.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value)));
    }

    private static Dictionary<string, string> FreshAssertion(LoginStart start) =>
        OpenIdSamples.Assertion(
            returnTo: start.ReturnTo,
            nonce: OpenIdSamples.Nonce(DateTimeOffset.UtcNow, Guid.NewGuid().ToString("N")[..8]));

    private async Task<(HttpResponseMessage Callback, IDictionary<string, string> Session)> LoginAsync(HttpClient client, string? returnUrl = null)
    {
        var start = await StartLoginAsync(client, returnUrl);
        var callback = await client.SendAsync(Get(CallbackUrl(start, FreshAssertion(start)), start.Cookies));
        return (callback, CookiesFrom(callback));
    }

    [Fact]
    public async Task LoginRedirectsToSteamWithOurCallbackAndAStateCookie()
    {
        using var client = Client();

        var start = await StartLoginAsync(client);

        var uri = new Uri(start.Location);
        Assert.Equal("steamcommunity.com", uri.Host);
        Assert.Equal("/openid/login", uri.AbsolutePath);
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        Assert.Equal("checkid_setup", query["openid.mode"]);
        Assert.Equal("http://localhost/auth/steam/callback?state=" + Uri.EscapeDataString(start.State), query["openid.return_to"]);
        Assert.Equal("http://localhost/", query["openid.realm"]);
        Assert.Equal(start.State, start.Cookies["aimdna.steam.state"]);
        Assert.True(start.State.Length >= 40);
    }

    [Fact]
    public async Task EachLoginGetsItsOwnState()
    {
        using var client = Client();

        var first = await StartLoginAsync(client);
        var second = await StartLoginAsync(client);

        Assert.NotEqual(first.State, second.State);
    }

    [Fact]
    public async Task CallbackWithAValidAssertionSignsTheUserInAndRedirectsToOnboarding()
    {
        using var client = Client();

        var (callback, session) = await LoginAsync(client);

        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Equal("/onboarding", callback.Headers.Location!.OriginalString);
        Assert.True(session.ContainsKey("aimdna.session"));
        var setCookie = string.Join("\n", callback.Headers.GetValues("Set-Cookie"));
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", setCookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OnboardingGreetsTheSignedInUserAndLinksToTheAuthenticationCodeWizard()
    {
        using var client = Client();
        var (_, session) = await LoginAsync(client);

        var html = WebUtility.HtmlDecode(await (await client.SendAsync(Get("/onboarding", session))).Content.ReadAsStringAsync());

        Assert.Contains("Kowalski", html);
        Assert.Contains("76561198000000001", html);
        Assert.Contains("https://help.steampowered.com/pl/wizard/HelpWithGameIssue/?appid=730&issueid=128&gamepad=0", html);
        Assert.Contains("target=\"_blank\"", html);
        Assert.Contains("noopener", html);
        Assert.DoesNotContain("Zaloguj przez Steam", html);
    }

    [Fact]
    public async Task HelpLinkFollowsThePageLanguage()
    {
        using var client = Client();
        var (_, session) = await LoginAsync(client);

        var html = WebUtility.HtmlDecode(await (await client.SendAsync(Get("/onboarding?lang=en", session))).Content.ReadAsStringAsync());
        var evil = WebUtility.HtmlDecode(await (await client.SendAsync(Get("/onboarding?lang=../../evil", session))).Content.ReadAsStringAsync());

        Assert.Contains("https://help.steampowered.com/en/wizard/HelpWithGameIssue/", html);
        Assert.Contains("https://help.steampowered.com/pl/wizard/HelpWithGameIssue/", evil);
        Assert.DoesNotContain("evil", evil);
    }

    [Fact]
    public async Task ApplicationApiKeyNeverReachesTheBrowser()
    {
        using var client = Client();
        var (callback, session) = await LoginAsync(client);

        var onboarding = await (await client.SendAsync(Get("/onboarding", session))).Content.ReadAsStringAsync();
        var anonymous = await (await client.SendAsync(Get("/onboarding"))).Content.ReadAsStringAsync();

        Assert.DoesNotContain(WebFixture.AppKey, onboarding);
        Assert.DoesNotContain(WebFixture.AppKey, anonymous);
        Assert.DoesNotContain(WebFixture.AppKey, string.Join("\n", callback.Headers.Select(h => string.Join(",", h.Value))));
        Assert.DoesNotContain(WebFixture.AppKey, callback.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task AnonymousOnboardingOffersTheSteamLoginAndStatusChipOnly()
    {
        using var client = Client();

        var html = WebUtility.HtmlDecode(await (await client.SendAsync(Get("/onboarding"))).Content.ReadAsStringAsync());

        Assert.Contains("Zaloguj przez Steam", html);
        Assert.Contains("brak połączenia", html);
        Assert.DoesNotContain("id=\"authCode\"", html);
    }

    [Fact]
    public async Task CallbackWithoutTheStateCookieIsRefused()
    {
        using var client = Client();
        var start = await StartLoginAsync(client);

        var callback = await client.SendAsync(Get(CallbackUrl(start, FreshAssertion(start))));

        Assert.Equal("/onboarding?error=state", callback.Headers.Location!.OriginalString);
        Assert.False(CookiesFrom(callback).ContainsKey("aimdna.session") && CookiesFrom(callback)["aimdna.session"].Length > 0);
    }

    [Fact]
    public async Task CallbackWithAnotherBrowsersStateIsRefused()
    {
        using var client = Client();
        var mine = await StartLoginAsync(client);
        var theirs = await StartLoginAsync(client);

        var callback = await client.SendAsync(Get(CallbackUrl(theirs, FreshAssertion(theirs)), mine.Cookies));

        Assert.Equal("/onboarding?error=state", callback.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task SteamRejectingTheAssertionEndsInAnErrorAndNoSession()
    {
        using var client = Client();
        _web.SteamConfirmsLogins = false;

        var (callback, session) = await LoginAsync(client);

        Assert.Equal("/onboarding?error=login_failed", callback.Headers.Location!.OriginalString);
        Assert.False(session.ContainsKey("aimdna.session"));
    }

    [Fact]
    public async Task CancelledLoginIsReportedOnThePage()
    {
        using var client = Client();
        var start = await StartLoginAsync(client);
        var cancelled = new Dictionary<string, string> { ["openid.ns"] = "http://specs.openid.net/auth/2.0", ["openid.mode"] = "cancel" };

        var callback = await client.SendAsync(Get(CallbackUrl(start, cancelled), start.Cookies));
        var page = await (await client.SendAsync(Get(callback.Headers.Location!.OriginalString))).Content.ReadAsStringAsync();

        Assert.Equal("/onboarding?error=cancelled", callback.Headers.Location.OriginalString);
        Assert.Contains("anulowane", page);
    }

    [Fact]
    public async Task ReplayingTheSameCallbackDoesNotLogInTwice()
    {
        using var client = Client();
        var start = await StartLoginAsync(client);
        var url = CallbackUrl(start, FreshAssertion(start));

        var first = await client.SendAsync(Get(url, start.Cookies));
        var second = await client.SendAsync(Get(url, start.Cookies));

        Assert.Equal("/onboarding", first.Headers.Location!.OriginalString);
        Assert.StartsWith("/onboarding?error=", second.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task AssertionForAnotherReturnAddressIsRefused()
    {
        using var client = Client();
        var start = await StartLoginAsync(client);
        var assertion = OpenIdSamples.Assertion(
            returnTo: "http://localhost/auth/steam/callback?state=other",
            nonce: OpenIdSamples.Nonce(DateTimeOffset.UtcNow, "Replay001"));

        var callback = await client.SendAsync(Get(CallbackUrl(start, assertion), start.Cookies));

        Assert.Equal("/onboarding?error=login_failed", callback.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task DuplicatedOpenIdParametersAreRefused()
    {
        using var client = Client();
        var start = await StartLoginAsync(client);

        var callback = await client.SendAsync(Get(
            CallbackUrl(start, FreshAssertion(start)) + "&openid.claimed_id=https%3A%2F%2Fevil.example",
            start.Cookies));

        Assert.Equal("/onboarding?error=login_failed", callback.Headers.Location!.OriginalString);
    }

    [Theory]
    [InlineData("//evil.example/steal")]
    [InlineData("https://evil.example")]
    [InlineData("/\\evil.example")]
    public async Task ReturnUrlCannotBeUsedAsAnOpenRedirect(string returnUrl)
    {
        using var client = Client();

        var (callback, _) = await LoginAsync(client, returnUrl);

        Assert.Equal("/onboarding", callback.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task LocalReturnUrlIsHonoured()
    {
        using var client = Client();

        var (callback, _) = await LoginAsync(client, "/matches");

        Assert.Equal("/matches", callback.Headers.Location!.OriginalString);
    }

    private static string Html(string raw) => WebUtility.HtmlDecode(raw);

    private async Task<(Dictionary<string, string> Cookies, string Token)> FormTokenAsync(HttpClient client, IDictionary<string, string> session)
    {
        var page = await client.SendAsync(Get("/onboarding", session));
        var html = await page.Content.ReadAsStringAsync();
        var match = System.Text.RegularExpressions.Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(match.Success, "the logout form must carry an antiforgery token");
        var cookies = new Dictionary<string, string>(session);
        foreach (var (name, value) in CookiesFrom(page))
        {
            cookies[name] = value;
        }

        return (cookies, match.Groups[1].Value);
    }

    private static HttpRequestMessage PostLogout(IDictionary<string, string> cookies, string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/auth/logout")
        {
            Content = new FormUrlEncodedContent(token is null
                ? new Dictionary<string, string>()
                : new Dictionary<string, string> { ["__RequestVerificationToken"] = token })
        };
        request.Headers.Add("Cookie", string.Join("; ", cookies.Select(c => $"{c.Key}={c.Value}")));
        return request;
    }

    [Fact]
    public async Task LogoutIsAPostWithAnAntiforgeryTokenAndClearsTheSession()
    {
        using var client = Client();
        var (_, session) = await LoginAsync(client);
        var (cookies, token) = await FormTokenAsync(client, session);

        var logout = await client.SendAsync(PostLogout(cookies, token));
        var cleared = CookiesFrom(logout);

        Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        Assert.Equal("/onboarding", logout.Headers.Location!.OriginalString);
        Assert.True(cleared.TryGetValue("aimdna.session", out var value) && value.Length == 0);
    }

    [Fact]
    public async Task LogoutWithoutTheAntiforgeryTokenIsRefusedAndKeepsTheSession()
    {
        using var client = Client();
        var (_, session) = await LoginAsync(client);
        var (cookies, _) = await FormTokenAsync(client, session);

        var noToken = await client.SendAsync(PostLogout(cookies, null));
        var wrongToken = await client.SendAsync(PostLogout(cookies, "forged-token"));
        var noCookie = await client.SendAsync(PostLogout(session, "forged-token"));

        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, wrongToken.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noCookie.StatusCode);
        Assert.DoesNotContain("aimdna.session", CookiesFrom(noToken).Keys);
        Assert.Contains("Kowalski", Html(await (await client.SendAsync(Get("/onboarding", session))).Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task LogoutByLinkIsNotPossible()
    {
        using var client = Client();
        var (_, session) = await LoginAsync(client);

        var response = await client.SendAsync(Get("/auth/logout", session));

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.DoesNotContain("aimdna.session", CookiesFrom(response).Keys);
        Assert.Contains("Kowalski", Html(await (await client.SendAsync(Get("/onboarding", session))).Content.ReadAsStringAsync()));
    }

    [Theory]
    [InlineData("/onboarding")]
    [InlineData("/matches")]
    [InlineData("/blazor")]
    public async Task SignedInHeaderShowsAvatarAndNickInsteadOfTheConnectLink(string path)
    {
        using var client = Client();
        var (_, session) = await LoginAsync(client);

        var html = Html(await (await client.SendAsync(Get(path, session))).Content.ReadAsStringAsync());

        Assert.Contains("id=\"user-menu\"", html);
        Assert.Contains("id=\"user-name\"", html);
        Assert.Contains("Kowalski", html);
        Assert.Contains("https://avatars.steamstatic.com/a_full.jpg", html);
        Assert.Contains("action=\"/auth/logout\"", html);
        Assert.Contains("method=\"post\"", html);
        Assert.Contains("__RequestVerificationToken", html);
        Assert.DoesNotContain("id=\"connect-steam\"", html);
        Assert.DoesNotContain("Połącz Steam", html);
        Assert.Contains(AppBranding.Name, html);
    }

    [Theory]
    [InlineData("/onboarding")]
    [InlineData("/matches")]
    [InlineData("/blazor")]
    public async Task AnonymousHeaderOffersToConnectSteam(string path)
    {
        using var client = Client();

        var html = Html(await (await client.SendAsync(Get(path))).Content.ReadAsStringAsync());

        Assert.Contains("id=\"connect-steam\"", html);
        Assert.DoesNotContain("id=\"user-menu\"", html);
        Assert.DoesNotContain("/auth/logout", html);
    }

    [Fact]
    public async Task DashboardHasNoSessionDropdownAndTheTitleUsesTheProductName()
    {
        using var client = Client();

        var html = Html(await (await client.SendAsync(Get("/blazor?match=anything"))).Content.ReadAsStringAsync());

        Assert.DoesNotContain("sessionSelect", html);
        Assert.DoesNotContain("<select id=\"sessionSelect\"", html);
        Assert.Contains($"<title>{AppBranding.Name} · Dashboard</title>", html);
        Assert.Contains($"<span class=\"brand-name\">{AppBranding.Name}</span>", html);
        Assert.DoesNotContain("MyszApp</span>", html);
        Assert.Contains("href=\"/matches\"", html);
    }

    [Fact]
    public async Task ForeignHostHeadersAreRejectedAgainstDnsRebinding()
    {
        using var client = Client("evil.example");

        var response = await client.SendAsync(Get("/auth/steam/login"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task LoopbackHostsAreAccepted()
    {
        using var client = Client("127.0.0.1");

        var response = await client.SendAsync(Get("/auth/steam/login"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    [Fact]
    public async Task StatusChipSaysDisconnectedWhenTheLoggerIsNotRunning()
    {
        using var client = Client();
        var (_, session) = await LoginAsync(client);

        var html = WebUtility.HtmlDecode(await (await client.SendAsync(Get("/onboarding", session))).Content.ReadAsStringAsync());

        Assert.Contains("Aplikacja w zasobniku: brak połączenia", html);
    }

    [Fact]
    public async Task StatusCardShowsTheLoggersImportStateWhenConnected()
    {
        using var client = Client();
        var (_, session) = await LoginAsync(client);
        var handler = new FakeBridgeHandler();
        using var server = new BridgeServer(handler, "AimDNA.Test." + Guid.NewGuid().ToString("N"), null, _web.BridgeInfoPath);
        server.Start();

        var html = WebUtility.HtmlDecode(await (await client.SendAsync(Get("/onboarding", session))).Content.ReadAsStringAsync());

        Assert.Contains("Aplikacja w zasobniku: połączona", html);
        Assert.Contains("Gotowy", html);
        Assert.Contains("ta strona", html);
        Assert.Contains(SampleCodes.Premier, html);
        Assert.DoesNotContain(server.Token, html);
    }

    [Fact]
    public async Task ExistingPagesAndApisKeepWorking()
    {
        using var client = Client();

        var matches = await client.SendAsync(Get("/matches"));
        var features = await client.SendAsync(Get("/api/features"));

        Assert.Equal(HttpStatusCode.OK, matches.StatusCode);
        Assert.Equal(HttpStatusCode.OK, features.StatusCode);
        Assert.Contains("Połącz Steam", WebUtility.HtmlDecode(await matches.Content.ReadAsStringAsync()));
    }
}
