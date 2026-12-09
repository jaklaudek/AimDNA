using System.Globalization;
using System.Text;
using System.Text.Json;

namespace AimDNA.Ingest;

public sealed record OpenIdResult(bool Success, ulong SteamId, string? Error, bool Cancelled = false)
{
    public static OpenIdResult Fail(string error) => new(false, 0, error);
}

/// <summary>
/// Steam sign-in over OpenID 2.0 (stateless mode): builds the <c>checkid_setup</c> redirect and verifies the
/// assertion by asking Steam to confirm it (<c>check_authentication</c>) after checking every field locally.
/// </summary>
public sealed class SteamOpenId
{
    public const string DefaultEndpoint = "https://steamcommunity.com/openid/login";

    private const string Namespace = "http://specs.openid.net/auth/2.0";
    private const string IdentifierSelect = "http://specs.openid.net/auth/2.0/identifier_select";
    private static readonly TimeSpan MaxNonceAge = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan MaxNonceFuture = TimeSpan.FromMinutes(5);

    private static readonly string[] RequiredSigned =
        ["op_endpoint", "claimed_id", "identity", "return_to", "response_nonce", "assoc_handle"];

    private readonly HttpClient _http;
    private readonly string _endpoint;
    private readonly string _claimedIdPrefix;
    private readonly TimeProvider _clock;
    private readonly Dictionary<string, DateTimeOffset> _seenNonces = new(StringComparer.Ordinal);
    private readonly object _nonceLock = new();

    public SteamOpenId(HttpClient http, string? endpoint = null, TimeProvider? clock = null)
    {
        _http = http;
        _endpoint = string.IsNullOrWhiteSpace(endpoint) ? DefaultEndpoint : endpoint.Trim();
        _claimedIdPrefix = new Uri(_endpoint).GetLeftPart(UriPartial.Authority) + "/openid/id/";
        _clock = clock ?? TimeProvider.System;
    }

    public string Endpoint => _endpoint;

    public string BuildLoginUrl(string returnTo, string realm)
    {
        var query = new StringBuilder();
        Append(query, "openid.ns", Namespace);
        Append(query, "openid.mode", "checkid_setup");
        Append(query, "openid.return_to", returnTo);
        Append(query, "openid.realm", realm);
        Append(query, "openid.identity", IdentifierSelect);
        Append(query, "openid.claimed_id", IdentifierSelect);
        return _endpoint + "?" + query;
    }

    public async Task<OpenIdResult> VerifyAsync(
        IReadOnlyDictionary<string, string> parameters,
        string expectedReturnTo,
        CancellationToken ct = default)
    {
        string? Get(string key) => parameters.TryGetValue("openid." + key, out var value) ? value : null;

        var mode = Get("mode");
        if (mode == "cancel")
        {
            return new OpenIdResult(false, 0, "Logowanie przez Steam zostało anulowane.", Cancelled: true);
        }

        if (Get("ns") != Namespace || mode != "id_res")
        {
            return OpenIdResult.Fail("Odpowiedź nie jest potwierdzeniem logowania OpenID 2.0.");
        }

        if (!string.Equals(Get("op_endpoint"), _endpoint, StringComparison.Ordinal))
        {
            return OpenIdResult.Fail("Odpowiedź pochodzi z nieoczekiwanego serwera.");
        }

        if (!string.Equals(Get("return_to"), expectedReturnTo, StringComparison.Ordinal))
        {
            return OpenIdResult.Fail("Adres powrotu nie zgadza się z żądaniem logowania.");
        }

        var claimed = Get("claimed_id");
        if (claimed is null || !string.Equals(claimed, Get("identity"), StringComparison.Ordinal) ||
            !claimed.StartsWith(_claimedIdPrefix, StringComparison.Ordinal) ||
            !SteamInputs.TryParseSteamId64(claimed[_claimedIdPrefix.Length..], out var steamId))
        {
            return OpenIdResult.Fail("Steam zwrócił niepoprawny identyfikator konta.");
        }

        var signed = (Get("signed") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (RequiredSigned.Any(field => !signed.Contains(field, StringComparer.Ordinal)) ||
            string.IsNullOrEmpty(Get("sig")))
        {
            return OpenIdResult.Fail("Odpowiedź Steam nie jest w pełni podpisana.");
        }

        var nonceError = CheckNonce(Get("response_nonce"));
        if (nonceError is not null)
        {
            return OpenIdResult.Fail(nonceError);
        }

        var form = parameters
            .Where(p => p.Key.StartsWith("openid.", StringComparison.Ordinal))
            .Select(p => new KeyValuePair<string, string>(p.Key, p.Key == "openid.mode" ? "check_authentication" : p.Value))
            .ToList();

        try
        {
            using var response = await _http.PostAsync(_endpoint, new FormUrlEncodedContent(form), ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return OpenIdResult.Fail($"Steam nie potwierdził logowania (HTTP {(int)response.StatusCode}).");
            }

            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var valid = body.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Any(line => line.Equals("is_valid:true", StringComparison.Ordinal));
            if (!valid)
            {
                return OpenIdResult.Fail("Steam odrzucił potwierdzenie logowania.");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return OpenIdResult.Fail("Nie udało się połączyć ze Steam, aby potwierdzić logowanie.");
        }

        if (!RememberNonce(Get("response_nonce")!))
        {
            return OpenIdResult.Fail("To potwierdzenie logowania zostało już użyte.");
        }

        return new OpenIdResult(true, steamId, null);
    }

    private string? CheckNonce(string? nonce)
    {
        if (string.IsNullOrEmpty(nonce) || nonce.Length < 20 || nonce.Length > 255 ||
            !DateTimeOffset.TryParseExact(nonce[..20], "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var issued))
        {
            return "Odpowiedź Steam ma niepoprawny znacznik czasu.";
        }

        var age = _clock.GetUtcNow() - issued;
        if (age > MaxNonceAge || age < -MaxNonceFuture)
        {
            return "Potwierdzenie logowania wygasło (sprawdź zegar systemowy) - spróbuj ponownie.";
        }

        return null;
    }

    private bool RememberNonce(string nonce)
    {
        var now = _clock.GetUtcNow();
        lock (_nonceLock)
        {
            foreach (var expired in _seenNonces.Where(p => p.Value <= now).Select(p => p.Key).ToList())
            {
                _seenNonces.Remove(expired);
            }

            return _seenNonces.TryAdd(nonce, now + MaxNonceAge + MaxNonceFuture);
        }
    }

    private static void Append(StringBuilder builder, string key, string value)
    {
        if (builder.Length > 0)
        {
            builder.Append('&');
        }

        builder.Append(Uri.EscapeDataString(key)).Append('=').Append(Uri.EscapeDataString(value));
    }
}

public sealed record SteamProfile(ulong SteamId, string Name, string? AvatarUrl, string? ProfileUrl);

/// <param name="Failure">Why the preferred route failed (also set when a fallback route then succeeded). Never holds secrets or URLs.</param>
/// <param name="Source">"api" or "xml" when <see cref="Profile"/> was found.</param>
public sealed record ProfileLookup(SteamProfile? Profile, string? Failure, string? Source = null);

/// <summary>Reads the public profile (nick, avatar) with <c>ISteamUser/GetPlayerSummaries</c>.</summary>
public sealed class SteamProfileApi
{
    public const string DefaultBaseUrl = "https://api.steampowered.com";

    public const string DefaultCommunityUrl = "https://steamcommunity.com";

    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly string _communityUrl;

    public SteamProfileApi(HttpClient http, string? baseUrl = null, string? communityUrl = null)
    {
        _http = http;
        _baseUrl = (string.IsNullOrWhiteSpace(baseUrl) ? DefaultBaseUrl : baseUrl.Trim()).TrimEnd('/');
        _communityUrl = (string.IsNullOrWhiteSpace(communityUrl) ? DefaultCommunityUrl : communityUrl.Trim()).TrimEnd('/');
    }

    /// <summary>
    /// Nick and avatar by the best available route: Web API (when a key is given), otherwise - or when the API refuses -
    /// the public community profile XML, which needs no key. <see cref="ProfileLookup.Failure"/> explains what went wrong
    /// (never contains the key or a URL).
    /// </summary>
    public async Task<ProfileLookup> LookupAsync(string? apiKey, ulong steamId, CancellationToken ct = default)
    {
        string? failure = null;
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            var api = await FetchFromApiAsync(apiKey, steamId, ct).ConfigureAwait(false);
            if (api.Profile is not null)
            {
                return api;
            }

            failure = api.Failure;
        }
        else
        {
            failure = "brak klucza Web API";
        }

        var xml = await FetchFromCommunityAsync(steamId, ct).ConfigureAwait(false);
        return xml.Profile is not null
            ? new ProfileLookup(xml.Profile, failure is null ? null : failure + "; użyto publicznego profilu XML", Source: "xml")
            : new ProfileLookup(null, $"{failure}; profil XML: {xml.Failure}");
    }

    public async Task<ProfileLookup> FetchFromCommunityAsync(ulong steamId, CancellationToken ct = default)
    {
        var url = $"{_communityUrl}/profiles/{steamId.ToString(CultureInfo.InvariantCulture)}/?xml=1";
        try
        {
            using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new ProfileLookup(null, $"HTTP {(int)response.StatusCode}");
            }

            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var profile = ParseCommunityXml(body, steamId);
            return profile is null
                ? new ProfileLookup(null, "niepoprawna odpowiedź")
                : new ProfileLookup(profile, null, Source: "xml");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return new ProfileLookup(null, ex is TaskCanceledException ? "przekroczono czas" : "błąd połączenia");
        }
    }

    public static SteamProfile? ParseCommunityXml(string xml, ulong steamId)
    {
        try
        {
            var settings = new System.Xml.XmlReaderSettings
            {
                DtdProcessing = System.Xml.DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 2_000_000
            };
            using var reader = System.Xml.XmlReader.Create(new StringReader(xml), settings);
            var root = System.Xml.Linq.XDocument.Load(reader).Root;
            if (root is null || root.Name.LocalName != "profile" ||
                root.Element("steamID64")?.Value.Trim() != steamId.ToString(CultureInfo.InvariantCulture))
            {
                return null;
            }

            var name = Clean(root.Element("steamID")?.Value) ?? steamId.ToString(CultureInfo.InvariantCulture);
            var avatar = SafeSteamImage(root.Element("avatarFull")?.Value?.Trim());
            return new SteamProfile(steamId, name, avatar, $"https://steamcommunity.com/profiles/{steamId.ToString(CultureInfo.InvariantCulture)}");
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    private async Task<ProfileLookup> FetchFromApiAsync(string apiKey, ulong steamId, CancellationToken ct)
    {
        var url = $"{_baseUrl}/ISteamUser/GetPlayerSummaries/v2/?key={Uri.EscapeDataString(apiKey)}&steamids={steamId.ToString(CultureInfo.InvariantCulture)}";
        try
        {
            using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new ProfileLookup(null, $"Web API: HTTP {(int)response.StatusCode}");
            }

            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var profile = Parse(json, steamId);
            return profile is null
                ? new ProfileLookup(null, "Web API: brak gracza w odpowiedzi")
                : new ProfileLookup(profile, null, Source: "api");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new ProfileLookup(null, ex is TaskCanceledException ? "Web API: przekroczono czas" : "Web API: błąd połączenia");
        }
    }

    /// <summary>Returns null when the key is missing/rejected or Steam is unreachable; never throws except on cancellation.</summary>
    public async Task<SteamProfile?> GetAsync(string? apiKey, ulong steamId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return null;
        }

        var url = $"{_baseUrl}/ISteamUser/GetPlayerSummaries/v2/?key={Uri.EscapeDataString(apiKey)}&steamids={steamId.ToString(CultureInfo.InvariantCulture)}";
        try
        {
            using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return Parse(json, steamId);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return null;
        }
    }

    public static SteamProfile? Parse(string json, ulong steamId)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("response", out var response) ||
            !response.TryGetProperty("players", out var players) ||
            players.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var player in players.EnumerateArray())
        {
            if (!player.TryGetProperty("steamid", out var id) ||
                id.GetString() != steamId.ToString(CultureInfo.InvariantCulture))
            {
                continue;
            }

            var name = Clean(player.TryGetProperty("personaname", out var n) ? n.GetString() : null) ?? steamId.ToString(CultureInfo.InvariantCulture);
            var avatar = SafeSteamImage(player.TryGetProperty("avatarfull", out var a) ? a.GetString() : null);
            var profile = SafeSteamLink(player.TryGetProperty("profileurl", out var p) ? p.GetString() : null);
            return new SteamProfile(steamId, name, avatar, profile);
        }

        return null;
    }

    private static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var cleaned = new string(text.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return cleaned.Length == 0 ? null : cleaned.Length > 64 ? cleaned[..64] : cleaned;
    }

    private static string? SafeSteamImage(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        (uri.Host.EndsWith(".steamstatic.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.EndsWith(".akamaihd.net", StringComparison.OrdinalIgnoreCase))
            ? uri.AbsoluteUri
            : null;

    private static string? SafeSteamLink(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.Host.Equals("steamcommunity.com", StringComparison.OrdinalIgnoreCase)
            ? uri.AbsoluteUri
            : null;
}
