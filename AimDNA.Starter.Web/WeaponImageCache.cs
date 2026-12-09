using System.Collections.Concurrent;
using System.Text.Json;
using AimDNA.Ingest;

namespace AimDNA.Starter.Web;

/// <summary>
/// Local cache of ByMyKel/CSGO-API base weapon images (MIT). Fallback when the match has no
/// paint kit (or skin meta is unavailable). Match skins use <see cref="SkinMetaCache"/> images.
/// </summary>
internal sealed class WeaponImageCache
{
    public const string RelativeRoot = "weapons/bymykel";
    public const string IndexFileName = "base_weapons.index.json";
    public const string ApiUrl = "https://raw.githubusercontent.com/ByMykel/CSGO-API/main/public/api/en/base_weapons.json";

    private readonly IWebHostEnvironment _env;
    private readonly IHttpClientFactory _http;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<string, string?> _urls = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string>? _imageByWeapon;
    private Task? _indexTask;

    public WeaponImageCache(IWebHostEnvironment env, IHttpClientFactory http)
    {
        _env = env;
        _http = http;
    }

    public string CacheDirectory => Path.Combine(_env.WebRootPath ?? "wwwroot", "weapons", "bymykel");

    /// <summary>Site-relative URL for a cached PNG, or null when missing / unknown.</summary>
    public string? TryGetUrl(string? weaponKey)
    {
        if (string.IsNullOrWhiteSpace(weaponKey))
        {
            return null;
        }

        var key = Normalize(weaponKey);
        if (_urls.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var file = Path.Combine(CacheDirectory, FileName(key));
        if (File.Exists(file) && new FileInfo(file).Length > 0)
        {
            var url = $"/{RelativeRoot}/{FileName(key)}";
            _urls[key] = url;
            return url;
        }

        return null;
    }

    /// <summary>Ensures the index + image for <paramref name="weaponKey"/> are on disk. Safe to call repeatedly.</summary>
    public async Task<string?> EnsureAsync(string? weaponKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(weaponKey) || !BestWeaponPerformer.IsGun(weaponKey))
        {
            return null;
        }

        var key = Normalize(weaponKey);
        var existing = TryGetUrl(key);
        if (existing is not null)
        {
            return existing;
        }

        await EnsureIndexAsync(ct).ConfigureAwait(false);
        string? remote;
        lock (_gate)
        {
            remote = _imageByWeapon is not null && _imageByWeapon.TryGetValue(key, out var u) ? u : null;
        }

        if (string.IsNullOrWhiteSpace(remote))
        {
            _urls[key] = null;
            return null;
        }

        Directory.CreateDirectory(CacheDirectory);
        EnsureNotice();
        var dest = Path.Combine(CacheDirectory, FileName(key));
        if (!File.Exists(dest) || new FileInfo(dest).Length == 0)
        {
            try
            {
                var client = _http.CreateClient(LoggerLinkService.HttpClientName);
                await using var stream = await client.GetStreamAsync(remote, ct).ConfigureAwait(false);
                await using var file = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.Read);
                await stream.CopyToAsync(file, ct).ConfigureAwait(false);
            }
            catch
            {
                _urls[key] = null;
                return null;
            }
        }

        var url = $"/{RelativeRoot}/{FileName(key)}";
        _urls[key] = url;
        return url;
    }

    public Task WarmAsync(IEnumerable<string?> weapons, CancellationToken ct = default) =>
        Task.WhenAll(weapons.Where(w => !string.IsNullOrWhiteSpace(w)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(w => EnsureAsync(w, ct)));

    private async Task EnsureIndexAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (_imageByWeapon is not null)
            {
                return;
            }

            _indexTask ??= LoadIndexAsync(ct);
        }

        await _indexTask!.ConfigureAwait(false);
    }

    private async Task LoadIndexAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(CacheDirectory);
        EnsureNotice();
        var indexPath = Path.Combine(CacheDirectory, IndexFileName);
        string json;
        if (File.Exists(indexPath) && new FileInfo(indexPath).Length > 100)
        {
            json = await File.ReadAllTextAsync(indexPath, ct).ConfigureAwait(false);
        }
        else
        {
            var client = _http.CreateClient(LoggerLinkService.HttpClientName);
            json = await client.GetStringAsync(ApiUrl, ct).ConfigureAwait(false);
            await File.WriteAllTextAsync(indexPath, json, ct).ConfigureAwait(false);
        }

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(json);
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            var id = el.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
            var image = el.TryGetProperty("image", out var imgEl) ? imgEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(image))
            {
                continue;
            }

            // id: "base_weapon-weapon_ak47"
            const string prefix = "base_weapon-";
            if (!id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var weapon = id[prefix.Length..];
            if (!weapon.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            map[Normalize(weapon)] = image;
        }

        lock (_gate)
        {
            _imageByWeapon = map;
        }
    }

    private void EnsureNotice()
    {
        var notice = Path.Combine(CacheDirectory, "NOTICE.txt");
        if (File.Exists(notice))
        {
            return;
        }

        Directory.CreateDirectory(CacheDirectory);
        File.WriteAllText(notice,
            """
            ByMyKel / CSGO-API — base weapon metadata and default model images
            ==================================================================
            Source API: https://github.com/ByMykel/CSGO-API (MIT License)
            Index cached from: https://raw.githubusercontent.com/ByMykel/CSGO-API/main/public/api/en/base_weapons.json
            Image URLs come from that JSON (typically Steam CDN economy images for default / base weapons).

            AimDNA caches these assets locally for the personal dashboard only.
            They represent the DEFAULT weapon model — NOT a match skin / paint kit
            (the CS2 demo parser used here does not export paint kits).

            Counter-Strike is a trademark of Valve Corporation. Redistribution of Valve
            assets may be restricted; do not redistribute commercially without checking
            Valve's and ByMyKel's terms. Full MIT text: https://github.com/ByMykel/CSGO-API/blob/main/LICENSE
            """);
    }

    private static string Normalize(string weapon) => BestWeaponPerformer.Normalize(weapon);

    private static string FileName(string weaponKey) =>
        weaponKey.Replace("weapon_", "", StringComparison.OrdinalIgnoreCase).ToLowerInvariant() + ".png";
}
