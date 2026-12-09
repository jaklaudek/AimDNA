using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Options;
using AimDNA.Ingest;

namespace AimDNA.Starter.Web;

/// <summary>Section <c>Steam</c> of the configuration (appsettings, user-secrets or environment variables).</summary>
public sealed class SteamWebOptions
{
    /// <summary>One Steam Web API key for the whole application. Never sent to the browser.</summary>
    public string? ApiKey { get; set; }

    /// <summary>Override of the OpenID endpoint (tests, local demo provider).</summary>
    public string? OpenIdEndpoint { get; set; }

    /// <summary>Override of the Steam Web API base URL (tests, local demo provider).</summary>
    public string? ApiBaseUrl { get; set; }

    /// <summary>Override of the public community profile host used for the keyless nick/avatar fallback (tests, local demo provider).</summary>
    public string? CommunityBaseUrl { get; set; }

    /// <summary>Override of the logger's bridge info file (tests).</summary>
    public string? BridgeInfoPath { get; set; }

    /// <summary>Override of the logger's DPAPI secret file (tests).</summary>
    public string? SecretsPath { get; set; }
}

/// <summary>
/// Finds the application's Steam Web API key: configuration first, then the logger over the local bridge (so the user
/// needs to enter the key only once, in the tray), then - when the logger is not running - its DPAPI store (same Windows user).
/// A key obtained from the logger is cached in memory for a few minutes; it is never logged.
/// </summary>
public sealed class SteamKeyProvider
{
    private static readonly TimeSpan BridgeKeyLifetime = TimeSpan.FromMinutes(10);

    private readonly SteamWebOptions _options;
    private readonly BridgeClient _bridge;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private string? _bridgeKey;
    private DateTimeOffset _bridgeKeyUntil;

    public SteamKeyProvider(IOptions<SteamWebOptions> options, TimeProvider? time = null)
    {
        _options = options.Value;
        _bridge = new BridgeClient(_options.BridgeInfoPath);
        _time = time ?? TimeProvider.System;
    }

    public string? ConfiguredKey => SteamInputs.NormalizeApiKey(_options.ApiKey);

    /// <summary>Configuration, then the logger's store file (no bridge call).</summary>
    public string? Resolve() => ConfiguredKey ?? LoggerKey();

    public async Task<string?> ResolveAsync(CancellationToken ct = default)
    {
        if (ConfiguredKey is { } configured)
        {
            return configured;
        }

        lock (_gate)
        {
            if (_bridgeKey is not null && _time.GetUtcNow() < _bridgeKeyUntil)
            {
                return _bridgeKey;
            }
        }

        var result = await _bridge.GetApiKeyAsync(ct).ConfigureAwait(false);
        if (result is { Ok: true, Data.ApiKey: { } key } && SteamInputs.NormalizeApiKey(key) is { } normalized)
        {
            lock (_gate)
            {
                _bridgeKey = normalized;
                _bridgeKeyUntil = _time.GetUtcNow() + BridgeKeyLifetime;
            }

            return normalized;
        }

        return LoggerKey();
    }

    /// <summary>Forgets a cached bridge key (Steam rejected it, or the user changed it in the tray).</summary>
    public void Invalidate()
    {
        lock (_gate)
        {
            _bridgeKey = null;
        }
    }

    private string? LoggerKey()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            return SteamInputs.NormalizeApiKey(new SecretStore(_options.SecretsPath).Get(SecretKeys.SteamApiKey));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

public sealed record SteamLoginOutcome(bool Success, SteamProfile? Profile, string ErrorCode, string? Error);

/// <summary>
/// Nick and avatar of a Steam account, cached. Looks the profile up with the application's Web API key (taken from the
/// configuration or from the logger) and falls back to the public community profile XML, which needs no key.
/// Failures are logged without URLs or keys and retried after a short pause; the Steam ID is the last-resort display name.
/// </summary>
public sealed class SteamProfileService
{
    private static readonly TimeSpan FoundLifetime = TimeSpan.FromHours(6);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan LookupTimeout = TimeSpan.FromSeconds(8);

    private readonly SteamProfileApi _api;
    private readonly SteamKeyProvider _keys;
    private readonly ILogger<SteamProfileService> _log;
    private readonly TimeProvider _time;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<ulong, Entry> _cache = new();

    private sealed record Entry(SteamProfile Profile, bool Found, DateTimeOffset Until);

    public SteamProfileService(SteamProfileApi api, SteamKeyProvider keys, ILogger<SteamProfileService> log, TimeProvider? time = null)
    {
        _api = api;
        _keys = keys;
        _log = log;
        _time = time ?? TimeProvider.System;
    }

    public static SteamProfile Placeholder(ulong steamId) =>
        new(steamId, steamId.ToString(CultureInfo.InvariantCulture), null, null);

    public async Task<SteamProfile> GetAsync(ulong steamId, CancellationToken ct = default)
    {
        var now = _time.GetUtcNow();
        if (_cache.TryGetValue(steamId, out var cached) && now < cached.Until)
        {
            return cached.Profile;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(LookupTimeout);
        ProfileLookup lookup;
        try
        {
            var key = await _keys.ResolveAsync(timeout.Token).ConfigureAwait(false);
            lookup = await _api.LookupAsync(key, steamId, timeout.Token).ConfigureAwait(false);
            if (lookup.Failure is { } apiFailure && (apiFailure.Contains("HTTP 401") || apiFailure.Contains("HTTP 403")))
            {
                _keys.Invalidate();
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            lookup = new ProfileLookup(null, "przekroczono czas");
        }

        if (lookup.Profile is { } profile)
        {
            if (lookup.Failure is not null)
            {
                _log.LogWarning("Profil Steam {SteamId}: {Reason}.", steamId, lookup.Failure);
            }

            _cache[steamId] = new Entry(profile, true, now + FoundLifetime);
            return profile;
        }

        _log.LogWarning("Nie udało się pobrać nicku i avatara Steam {SteamId}: {Reason}.", steamId, lookup.Failure ?? "nieznany powód");
        var placeholder = _cache.TryGetValue(steamId, out var previous) && previous.Found ? previous.Profile : Placeholder(steamId);
        _cache[steamId] = new Entry(placeholder, previous?.Found ?? false, now + RetryAfter);
        return placeholder;
    }
}

public sealed class SteamAuthService
{
    public const string CallbackPath = "/auth/steam/callback";

    private readonly SteamOpenId _openId;
    private readonly SteamProfileService _profiles;

    public SteamAuthService(SteamOpenId openId, SteamProfileService profiles)
    {
        _openId = openId;
        _profiles = profiles;
    }

    /// <summary>The callback URL echoed back by Steam; the per-login <paramref name="state"/> ties it to the browser that started the login.</summary>
    public static string ReturnTo(string origin, string state) =>
        $"{origin}{CallbackPath}?state={Uri.EscapeDataString(state)}";

    public string BuildLoginUrl(string origin, string state) =>
        _openId.BuildLoginUrl(ReturnTo(origin, state), origin + "/");

    public async Task<SteamLoginOutcome> CompleteAsync(
        IReadOnlyDictionary<string, string> openIdParameters,
        string origin,
        string state,
        CancellationToken ct)
    {
        var result = await _openId.VerifyAsync(openIdParameters, ReturnTo(origin, state), ct);
        if (!result.Success)
        {
            return new SteamLoginOutcome(false, null, result.Cancelled ? "cancelled" : "login_failed", result.Error);
        }

        var profile = await _profiles.GetAsync(result.SteamId, ct);
        return new SteamLoginOutcome(true, profile, "", null);
    }

    public static ClaimsPrincipal CreatePrincipal(SteamProfile profile)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, profile.SteamId.ToString(CultureInfo.InvariantCulture)),
            new(ClaimTypes.Name, profile.Name)
        };
        if (profile.AvatarUrl is not null)
        {
            claims.Add(new Claim(SteamClaims.Avatar, profile.AvatarUrl));
        }

        if (profile.ProfileUrl is not null)
        {
            claims.Add(new Claim(SteamClaims.ProfileUrl, profile.ProfileUrl));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
    }
}

public static class SteamClaims
{
    public const string Avatar = "urn:aimdna:avatar";
    public const string ProfileUrl = "urn:aimdna:profileurl";

    public static SteamProfile? ToProfile(ClaimsPrincipal? user)
    {
        if (user?.Identity?.IsAuthenticated != true ||
            !ulong.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            return null;
        }

        return new SteamProfile(id, user.FindFirstValue(ClaimTypes.Name) ?? id.ToString(CultureInfo.InvariantCulture),
            user.FindFirstValue(Avatar), user.FindFirstValue(ProfileUrl));
    }
}

public static class LocalUrl
{
    public const string DefaultTarget = "/onboarding";

    /// <summary>Accepts only site-relative paths (no scheme, no host, no protocol-relative URLs).</summary>
    public static string Normalize(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > 200 || url[0] != '/' ||
            url.StartsWith("//", StringComparison.Ordinal) || url.Contains('\\') ||
            url.Any(char.IsControl))
        {
            return DefaultTarget;
        }

        return url;
    }
}

public sealed record CodeTestResult(bool Ok, string Message);

/// <summary>Talks to the logger over the local bridge and runs the optional code test with the application's API key.</summary>
public sealed class LoggerLinkService
{
    public const string HttpClientName = "steam";

    private readonly BridgeClient _client;
    private readonly SteamKeyProvider _keys;
    private readonly SteamWebApi _api;

    public LoggerLinkService(IOptions<SteamWebOptions> options, SteamKeyProvider keys, IHttpClientFactory httpClientFactory)
    {
        _client = new BridgeClient(options.Value.BridgeInfoPath);
        _keys = keys;
        _api = new SteamWebApi(httpClientFactory.CreateClient(HttpClientName), options.Value.ApiBaseUrl);
    }

    public Task<BridgeResult<BridgeStatus>> GetStatusAsync(CancellationToken ct = default) => _client.GetStatusAsync(ct);

    /// <summary>Wizard settings as the tray app has them (single source of truth: the logger's settings.json).</summary>
    public Task<BridgeResult<SetupState>> GetSetupAsync(CancellationToken ct = default) => _client.GetSetupAsync(ct);

    public Task<BridgeResult<SetupSaveResult>> SaveSetupAsync(SetupProfile profile, string? step, CancellationToken ct = default) =>
        _client.SaveSetupAsync(new SetupSaveRequest(profile, step, "web"), ct);

    /// <summary>Approve / reject / retry import jobs; the logger owns the queue, the page only asks.</summary>
    public async Task<(bool Ok, string Message)> JobActionAsync(string action, long? jobId, CancellationToken ct = default) =>
        await JobActionAsync(action, jobId, steamId: null, ct);

    public async Task<(bool Ok, string Message)> JobActionAsync(string action, long? jobId, string? steamId, CancellationToken ct = default)
    {
        var result = await _client.JobActionAsync(new BridgeJobRequest(action, jobId, steamId), ct);
        return result.Outcome switch
        {
            BridgeOutcome.Ok when result.Data is { } data => (data.Ok, data.Message),
            BridgeOutcome.NotRunning => (false, "Aplikacja w zasobniku nie jest uruchomiona - uruchom ją, żeby zatwierdzać mecze."),
            BridgeOutcome.Unauthorized => (false, "Aplikacja w zasobniku odrzuciła połączenie. Uruchom ją ponownie i odśwież stronę."),
            _ => (false, result.Message ?? "Nie udało się połączyć z aplikacją w zasobniku.")
        };
    }

    /// <summary>Hands uploaded demo files to the tray app (writes into uploads folder first).</summary>
    public async Task<(bool Ok, string Message, long? JobId)> UploadMatchAsync(BridgeUploadRequest request, CancellationToken ct = default)
    {
        var result = await _client.UploadAsync(request, ct);
        return result.Outcome switch
        {
            BridgeOutcome.Ok when result.Data is { } data => (data.Accepted, data.Message, data.JobId),
            BridgeOutcome.NotRunning => (false, "Aplikacja w zasobniku nie jest uruchomiona - uruchom ją, żeby wgrać demo.", null),
            BridgeOutcome.Unauthorized => (false, "Aplikacja w zasobniku odrzuciła połączenie. Uruchom ją ponownie i odśwież stronę.", null),
            _ => (false, result.Message ?? "Nie udało się przekazać plików do aplikacji.", null)
        };
    }

    public Task<BridgeResult<BridgeConfigureResult>> ConfigureAsync(
        ulong steamId, string? authCode, string? shareCode, string? name, CancellationToken ct = default) =>
        _client.ConfigureAsync(new BridgeConfigureRequest(
            steamId.ToString(CultureInfo.InvariantCulture), authCode, shareCode, _keys.ConfiguredKey, name), ct);

    public async Task<CodeTestResult> TestAsync(ulong steamId, string authCode, string shareCode, CancellationToken ct = default)
    {
        var key = await _keys.ResolveAsync(ct);
        if (key is null)
        {
            return new CodeTestResult(false,
                "Aplikacja nie ma klucza Steam Web API, więc nie mogę sprawdzić kodów. Dodaj go w konfiguracji (Steam:ApiKey) albo w oknie „Import meczów” w tray.");
        }

        var result = await _api.GetNextMatchSharingCodeAsync(
            key, steamId.ToString(CultureInfo.InvariantCulture), authCode, shareCode, ct);
        return result.Status switch
        {
            NextCodeStatus.NoNewMatch => new CodeTestResult(true, "Kody są poprawne. Po tym kodzie nie ma jeszcze nowszych meczów."),
            NextCodeStatus.NewCode => new CodeTestResult(true, "Kody są poprawne. Steam widzi już nowszy mecz - zostanie zaimportowany."),
            NextCodeStatus.BadKnownCode => new CodeTestResult(false, "Steam nie rozpoznał ostatniego kodu meczu (zły albo zbyt stary). Skopiuj kod z najnowszego meczu."),
            NextCodeStatus.Unauthorized => new CodeTestResult(false, "Steam odrzucił zapytanie. Sprawdź Game Authentication Code (wygeneruj go ponownie, jeśli minął czas) - ewentualnie klucz Web API aplikacji jest nieprawidłowy."),
            NextCodeStatus.RateLimited => new CodeTestResult(false, "Steam ogranicza zapytania. Spróbuj ponownie za kilka minut."),
            _ => new CodeTestResult(false, result.Message ?? "Nie udało się połączyć ze Steam Web API.")
        };
    }
}

public static class SteamAuthEndpoints
{
    private const string StateCookie = "aimdna.steam.state";
    private const string ReturnCookie = "aimdna.steam.return";

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/auth/steam/login", (HttpContext ctx, SteamAuthService steam, string? returnUrl) =>
        {
            var state = BridgeProtocol.NewToken();
            var options = new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                IsEssential = true,
                MaxAge = TimeSpan.FromMinutes(15),
                Path = "/auth"
            };
            ctx.Response.Cookies.Append(StateCookie, state, options);
            ctx.Response.Cookies.Append(ReturnCookie, LocalUrl.Normalize(returnUrl), options);
            return Results.Redirect(steam.BuildLoginUrl(Origin(ctx), state));
        });

        app.MapGet(SteamAuthService.CallbackPath, async (HttpContext ctx, SteamAuthService steam, CancellationToken ct) =>
        {
            var state = ctx.Request.Cookies[StateCookie];
            var target = LocalUrl.Normalize(ctx.Request.Cookies[ReturnCookie]);
            ctx.Response.Cookies.Delete(StateCookie, new CookieOptions { Path = "/auth" });
            ctx.Response.Cookies.Delete(ReturnCookie, new CookieOptions { Path = "/auth" });

            if (string.IsNullOrEmpty(state) || ctx.Request.Query["state"] != state)
            {
                return Results.Redirect(ErrorTarget("state"));
            }

            var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (key, values) in ctx.Request.Query)
            {
                if (!key.StartsWith("openid.", StringComparison.Ordinal))
                {
                    continue;
                }

                if (values.Count != 1)
                {
                    return Results.Redirect(ErrorTarget("login_failed"));
                }

                parameters[key] = values[0]!;
            }

            var outcome = await steam.CompleteAsync(parameters, Origin(ctx), state, ct);
            if (!outcome.Success)
            {
                return Results.Redirect(ErrorTarget(outcome.ErrorCode));
            }

            await ctx.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                SteamAuthService.CreatePrincipal(outcome.Profile!),
                new AuthenticationProperties { IsPersistent = true, ExpiresUtc = DateTimeOffset.UtcNow.AddDays(14) });
            return Results.Redirect(target);
        });

        // Signing out changes state, so it is POST-only and needs the antiforgery token the page's form carries;
        // a link or image on another site cannot log the user out.
        app.MapPost("/auth/logout", async (HttpContext ctx, IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(ctx))
            {
                return Results.BadRequest("Nieprawidłowy token formularza. Odśwież stronę i spróbuj ponownie.");
            }

            await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Redirect(LocalUrl.DefaultTarget);
        });

        app.MapGet("/auth/logout", (HttpContext ctx) =>
        {
            ctx.Response.Headers.Allow = "POST";
            return Results.StatusCode(StatusCodes.Status405MethodNotAllowed);
        });
    }

    private static string Origin(HttpContext ctx) => $"{ctx.Request.Scheme}://{ctx.Request.Host}";

    private static string ErrorTarget(string code) => $"{LocalUrl.DefaultTarget}?error={Uri.EscapeDataString(code)}";
}
