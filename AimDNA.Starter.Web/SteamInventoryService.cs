using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using AimDNA.Ingest;

namespace AimDNA.Starter.Web;

/// <summary>One CS2 Music Kit the player owns, as reported by their own Steam inventory.</summary>
public sealed record OwnedMusicKit(string Slug, string DisplayName);

/// <summary>Przedmiot do gablotki przy awatarze: medal serwisowy, moneta z Majora, pin (z ekwipunku Steam).</summary>
/// <param name="Kind">medal / coin / pin / other</param>
public sealed record ShowcaseItem(string Name, string IconUrl, string Kind, string? RarityColor);

/// <summary>
/// Looks up which CS2 Music Kits a player owns via Steam's public inventory endpoint (no API key needed —
/// this is the same JSON steamcommunity.com/inventory/... pages use). CS2 never reports which kit a player
/// has *equipped* through any stable public API (that moved into the in-game loadout system), so this can
/// only ever answer "what do they own", not "what's active right now" — the dashboard asks the player to
/// confirm which one is their MVP kit.
/// </summary>
public sealed class SteamInventoryService
{
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(12);
    private static readonly TimeSpan NegativeCacheLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan LookupTimeout = TimeSpan.FromSeconds(8);
    private static readonly Regex MusicKitPrefix = new(@"^(StatTrak™\s*)?Music Kit\s*[\|:\-]\s*", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly IHttpClientFactory _httpFactory;
    private readonly IWebHostEnvironment _env;
    private readonly ILogger<SteamInventoryService> _log;
    private readonly ConcurrentDictionary<ulong, (IReadOnlyList<OwnedMusicKit> Kits, DateTimeOffset Until)> _cache = new();
    private readonly ConcurrentDictionary<ulong, IReadOnlyList<ShowcaseItem>> _showcase = new();
    private readonly Lazy<IReadOnlyDictionary<string, string>> _catalogByName;

    public SteamInventoryService(IHttpClientFactory httpFactory, IWebHostEnvironment env, ILogger<SteamInventoryService> log)
    {
        _httpFactory = httpFactory;
        _env = env;
        _log = log;
        _catalogByName = new Lazy<IReadOnlyDictionary<string, string>>(LoadCatalog);
    }

    public async Task<IReadOnlyList<OwnedMusicKit>> GetOwnedMusicKitsAsync(ulong steamId64, CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        if (_cache.TryGetValue(steamId64, out var cached) && now < cached.Until)
        {
            return cached.Kits;
        }

        try
        {
            var client = _httpFactory.CreateClient(LoggerLinkService.HttpClientName);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(LookupTimeout);
            using var response = await client
                .GetAsync($"https://steamcommunity.com/inventory/{steamId64}/730/2?l=english&count=2000", timeout.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _log.LogInformation("Steam inventory {SteamId}: HTTP {Status}.", steamId64, (int)response.StatusCode);
                return Store(steamId64, cached.Kits ?? Array.Empty<OwnedMusicKit>(), now + NegativeCacheLifetime);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token).ConfigureAwait(false);
            var kits = ParseMusicKits(doc.RootElement);
            _showcase[steamId64] = ParseShowcase(doc.RootElement);
            return Store(steamId64, kits, now + CacheLifetime);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _log.LogInformation(ex, "Steam inventory {SteamId}: lookup failed.", steamId64);
            return cached.Kits ?? Array.Empty<OwnedMusicKit>();
        }
    }

    private IReadOnlyList<OwnedMusicKit> Store(ulong steamId64, IReadOnlyList<OwnedMusicKit> kits, DateTimeOffset until)
    {
        _cache[steamId64] = (kits, until);
        return kits;
    }

    private List<OwnedMusicKit> ParseMusicKits(JsonElement root)
    {
        var result = new List<OwnedMusicKit>();
        if (!root.TryGetProperty("descriptions", out var descriptions) || descriptions.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in descriptions.EnumerateArray())
        {
            var isMusicKit = item.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Array &&
                tags.EnumerateArray().Any(t =>
                    t.TryGetProperty("category", out var cat) && cat.ValueEquals("Type") &&
                    t.TryGetProperty("name", out var tagName) && tagName.ValueEquals("Music Kit"));
            if (!isMusicKit)
            {
                continue;
            }

            var displayName = item.TryGetProperty("market_name", out var mn) ? mn.GetString() : null;
            displayName ??= item.TryGetProperty("name", out var n) ? n.GetString() : null;
            if (string.IsNullOrWhiteSpace(displayName) || !seen.Add(displayName))
            {
                continue;
            }

            var bare = MusicKitPrefix.Replace(displayName, "").Trim();
            if (_catalogByName.Value.TryGetValue(Normalize(bare), out var slug))
            {
                result.Add(new OwnedMusicKit(slug, bare));
            }
            // No local sound file for this kit (not every Music Kit ships a roundmvpanthem in the
            // client, or the name didn't match) — skip it rather than offering a slug that 404s.
        }

        return result;
    }

    /// <summary>
    /// Kolekcjonerskie przedmioty z tego samego zapytania o ekwipunek co music kity (bez drugiego żądania do Steam).
    /// Pusta lista, gdy ekwipunek jest prywatny albo nie ma w nim medali, monet ani pinów.
    /// </summary>
    public async Task<IReadOnlyList<ShowcaseItem>> GetShowcaseAsync(ulong steamId64, CancellationToken ct = default)
    {
        if (!_cache.TryGetValue(steamId64, out var cached) || DateTimeOffset.UtcNow >= cached.Until || !_showcase.ContainsKey(steamId64))
        {
            await GetOwnedMusicKitsAsync(steamId64, ct).ConfigureAwait(false);
        }

        return _showcase.TryGetValue(steamId64, out var items) ? items : Array.Empty<ShowcaseItem>();
    }

    internal static List<ShowcaseItem> ParseShowcase(JsonElement root)
    {
        var result = new List<ShowcaseItem>();
        if (!root.TryGetProperty("descriptions", out var descriptions) || descriptions.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in descriptions.EnumerateArray())
        {
            string? type = null, rarityColor = null;
            if (item.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Array)
            {
                foreach (var t in tags.EnumerateArray())
                {
                    if (!t.TryGetProperty("category", out var cat))
                    {
                        continue;
                    }

                    if (cat.ValueEquals("Type"))
                    {
                        type = t.TryGetProperty("internal_name", out var inn) ? inn.GetString() : null;
                    }
                    else if (cat.ValueEquals("Rarity") && t.TryGetProperty("color", out var col))
                    {
                        rarityColor = "#" + col.GetString();
                    }
                }
            }

            if (!string.Equals(type, "CSGO_Type_Collectible", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var name = item.TryGetProperty("market_name", out var mn) ? mn.GetString() : null;
            name ??= item.TryGetProperty("name", out var n) ? n.GetString() : null;
            var icon = item.TryGetProperty("icon_url", out var iu) ? iu.GetString() : null;
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(icon) || !seen.Add(name))
            {
                continue;
            }

            result.Add(new ShowcaseItem(name, $"https://community.akamai.steamstatic.com/economy/image/{icon}/96fx96f",
                ShowcaseKind(name), rarityColor));
        }

        // Jak w profilu CS2: najpierw monety i trofea z turniejów, potem medale serwisowe, na końcu piny.
        return result
            .OrderBy(i => i.Kind switch { "coin" => 0, "medal" => 1, "pin" => 2, _ => 3 })
            .ThenByDescending(i => i.Name, StringComparer.Ordinal)
            .ToList();
    }

    internal static string ShowcaseKind(string name)
    {
        if (name.Contains("Coin", StringComparison.OrdinalIgnoreCase) || name.Contains("Trophy", StringComparison.OrdinalIgnoreCase))
        {
            return "coin";
        }

        if (name.Contains("Medal", StringComparison.OrdinalIgnoreCase))
        {
            return "medal";
        }

        return name.Contains("Pin", StringComparison.OrdinalIgnoreCase) ? "pin" : "other";
    }

    private static string Normalize(string name) => name.Trim().ToLowerInvariant();

    /// <summary>slug/original-name -> ... and display name -> slug, built from the catalog written
    /// alongside the extracted MP3s (see wwwroot/audio/music/NOTICE.txt for how they were produced).</summary>
    private Dictionary<string, string> LoadCatalog()
    {
        var map = new Dictionary<string, string>();
        try
        {
            var path = Path.Combine(_env.WebRootPath, "audio", "music", "catalog.json");
            if (!File.Exists(path))
            {
                return map;
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            foreach (var entry in doc.RootElement.EnumerateArray())
            {
                var slug = entry.GetProperty("slug").GetString();
                var name = entry.GetProperty("name").GetString();
                if (!string.IsNullOrWhiteSpace(slug) && !string.IsNullOrWhiteSpace(name))
                {
                    map[Normalize(name)] = slug;
                }
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Music kit catalog: failed to load.");
        }

        return map;
    }
}
