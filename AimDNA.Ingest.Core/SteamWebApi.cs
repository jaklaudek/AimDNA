using System.Net;
using System.Text.Json;

namespace AimDNA.Ingest;

public enum NextCodeStatus
{
    NewCode,
    NoNewMatch,
    BadKnownCode,
    Unauthorized,
    RateLimited,
    Error
}

public sealed record NextCodeResult(NextCodeStatus Status, string? Code = null, string? Message = null, TimeSpan? RetryAfter = null);

/// <summary>Client for <c>ICSGOPlayers_730/GetNextMatchSharingCode</c>. Never puts the key into messages.</summary>
public sealed class SteamWebApi
{
    public const string Endpoint = "https://api.steampowered.com/ICSGOPlayers_730/GetNextMatchSharingCode/v1";

    private readonly HttpClient _http;
    private readonly string _endpoint;

    /// <param name="baseUrl">Replaces <c>https://api.steampowered.com</c> (tests and the local demo provider only).</param>
    public SteamWebApi(HttpClient http, string? baseUrl = null)
    {
        _http = http;
        _endpoint = string.IsNullOrWhiteSpace(baseUrl)
            ? Endpoint
            : baseUrl.Trim().TrimEnd('/') + "/ICSGOPlayers_730/GetNextMatchSharingCode/v1";
    }

    public async Task<NextCodeResult> GetNextMatchSharingCodeAsync(
        string apiKey,
        string steamId64,
        string authCode,
        string knownCode,
        CancellationToken ct = default)
    {
        var url = $"{_endpoint}?key={Uri.EscapeDataString(apiKey)}&steamid={Uri.EscapeDataString(steamId64)}" +
                  $"&steamidkey={Uri.EscapeDataString(authCode)}&knowncode={Uri.EscapeDataString(knownCode)}";
        try
        {
            using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
            switch (response.StatusCode)
            {
                case HttpStatusCode.Accepted:
                    return new NextCodeResult(NextCodeStatus.NoNewMatch);
                case HttpStatusCode.PreconditionFailed:
                    return new NextCodeResult(NextCodeStatus.BadKnownCode, Message: "Valve odrzuciło ostatni kod (zły lub starszy niż ~1 miesiąc).");
                case HttpStatusCode.Unauthorized:
                case HttpStatusCode.Forbidden:
                    return new NextCodeResult(NextCodeStatus.Unauthorized, Message: "Nieprawidłowy klucz Web API lub kod uwierzytelniający.");
                case HttpStatusCode.TooManyRequests:
                    return new NextCodeResult(NextCodeStatus.RateLimited, Message: "Limit zapytań Steam Web API.",
                        RetryAfter: response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(10));
            }

            if (!response.IsSuccessStatusCode)
            {
                return new NextCodeResult(NextCodeStatus.Error, Message: $"Steam Web API: HTTP {(int)response.StatusCode}.");
            }

            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseBody(json);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new NextCodeResult(NextCodeStatus.Error, Message: Redact($"Steam Web API: {ex.GetType().Name}", apiKey, authCode));
        }
    }

    internal static NextCodeResult ParseBody(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("result", out var result) ||
                !result.TryGetProperty("nextcode", out var next))
            {
                return new NextCodeResult(NextCodeStatus.Error, Message: "Nieoczekiwana odpowiedź Steam Web API.");
            }

            var code = next.GetString();
            if (string.IsNullOrWhiteSpace(code) || code.Equals("n/a", StringComparison.OrdinalIgnoreCase))
            {
                return new NextCodeResult(NextCodeStatus.NoNewMatch);
            }

            var normalized = ShareCode.Normalize(code);
            return normalized is null
                ? new NextCodeResult(NextCodeStatus.Error, Message: "Steam zwrócił niepoprawny share code.")
                : new NextCodeResult(NextCodeStatus.NewCode, normalized);
        }
        catch (JsonException)
        {
            return new NextCodeResult(NextCodeStatus.Error, Message: "Odpowiedź Steam Web API nie jest JSON-em.");
        }
    }

    public static string Redact(string text, params string[] secrets)
    {
        foreach (var secret in secrets.Where(s => !string.IsNullOrEmpty(s)))
        {
            text = text.Replace(secret, "***", StringComparison.Ordinal);
        }

        return text;
    }
}

public sealed record PollResult(NextCodeStatus Status, IReadOnlyList<IngestJob> NewJobs, string? Message);

/// <summary>Follows the share-code chain from the last known code and enqueues every newer match.</summary>
public sealed class ShareCodePoller
{
    private readonly MatchStore _store;
    private readonly JobQueue _queue;
    private readonly SteamWebApi _api;

    public ShareCodePoller(MatchStore store, JobQueue queue, SteamWebApi api)
    {
        _store = store;
        _queue = queue;
        _api = api;
    }

    public async Task<PollResult> PollAsync(
        string apiKey,
        string steamId64,
        string authCode,
        bool autoApprove,
        CancellationToken ct = default,
        int maxSteps = 10)
    {
        var known = _store.GetChain(steamId64);
        if (known is null)
        {
            return new PollResult(NextCodeStatus.BadKnownCode, Array.Empty<IngestJob>(),
                "Brak ostatniego share code - wpisz go w ustawieniach.");
        }

        var created = new List<IngestJob>();
        for (var step = 0; step < maxSteps; step++)
        {
            var result = await _api.GetNextMatchSharingCodeAsync(apiKey, steamId64, authCode, known, ct).ConfigureAwait(false);
            if (result.Status != NextCodeStatus.NewCode)
            {
                return new PollResult(result.Status, created, result.Message);
            }

            var (job, wasCreated) = _queue.EnqueueShareCode(result.Code!, autoApprove, "steam-web-api");
            if (wasCreated)
            {
                created.Add(job);
            }

            known = result.Code!;
            _store.SetChain(steamId64, known);
        }

        return new PollResult(NextCodeStatus.NewCode, created, null);
    }
}
