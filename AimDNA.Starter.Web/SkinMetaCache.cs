using System.Text.Json;
using AimDNA.Ingest;

namespace AimDNA.Starter.Web;

/// <summary>
/// Maps (weapon, paint kit) → CS rarity slug + skin image/name, using ByMyKel/CSGO-API (MIT).
/// Prefers published <c>pl/skins.json</c>; when missing on main, localizes EN skins with Valve
/// Polish tokens from counter-strike-file-tracker (<c>PaintKit_*_Tag</c>).
/// </summary>
internal sealed class SkinMetaCache
{
    public const string ApiUrlPl = "https://raw.githubusercontent.com/ByMykel/CSGO-API/main/public/api/pl/skins.json";
    public const string ApiUrlEn = "https://raw.githubusercontent.com/ByMykel/CSGO-API/main/public/api/en/skins.json";
    public const string PolishTokensUrl =
        "https://raw.githubusercontent.com/ByMykel/counter-strike-file-tracker/main/static/csgo_polish.json";

    public const string RelativeIndexPath = "weapons/bymykel/skins.index.pl.json";
    public const string RelativeEnIndexPath = "weapons/bymykel/skins.index.json";

    private readonly IWebHostEnvironment _env;
    private readonly IHttpClientFactory _http;
    private readonly object _gate = new();
    private Dictionary<(string Weapon, int Paint), SkinMeta>? _map;
    private Task? _load;

    public SkinMetaCache(IWebHostEnvironment env, IHttpClientFactory http)
    {
        _env = env;
        _http = http;
    }

    public string CacheDirectory => Path.Combine(_env.WebRootPath ?? "wwwroot", "weapons", "bymykel");

    public bool IsReady
    {
        get { lock (_gate) { return _map is not null; } }
    }

    public SkinMeta? TryGet(string? weaponKey, int? paintKit)
    {
        if (string.IsNullOrWhiteSpace(weaponKey) || paintKit is not > 0)
        {
            return null;
        }

        EnsureLoadedBlocking();
        var key = (BestWeaponPerformer.Normalize(weaponKey), paintKit.Value);
        return _map is not null && _map.TryGetValue(key, out var meta) ? meta : null;
    }

    public string? TryRaritySlug(string? weaponKey, int? paintKit) =>
        TryGet(weaponKey, paintKit)?.RaritySlug;

    public Task EnsureLoadedAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_map is not null)
            {
                return Task.CompletedTask;
            }

            if (_load is { IsCompletedSuccessfully: true })
            {
                return _load;
            }

            if (_load is null || _load.IsFaulted || _load.IsCanceled)
            {
                _load = LoadAsync(ct);
            }

            return _load;
        }
    }

    private void EnsureLoadedBlocking()
    {
        try
        {
            EnsureLoadedAsync().GetAwaiter().GetResult();
        }
        catch
        {
            // Best-effort; glow / skin preview stay off when meta is unavailable.
        }
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        var client = _http.CreateClient(LoggerLinkService.HttpClientName);
        var skinsJson = await ReadSkinsJsonAsync(client, ct).ConfigureAwait(false);
        var tokens = await ReadPolishTokensAsync(client, ct).ConfigureAwait(false);
        var map = Parse(skinsJson, tokens);
        TryWriteCache(Path.Combine(CacheDirectory, "skins.index.pl.json"), skinsJson);

        lock (_gate)
        {
            _map = map;
        }
    }

    private async Task<string> ReadSkinsJsonAsync(HttpClient client, CancellationToken ct)
    {
        // Prefer a previously built Polish cache.
        foreach (var path in PhysicalCandidates("skins.index.pl.json"))
        {
            if (File.Exists(path) && new FileInfo(path).Length > 1000)
            {
                return await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            }
        }

        var plFile = _env.WebRootFileProvider.GetFileInfo(RelativeIndexPath);
        if (plFile.Exists && plFile.Length > 1000)
        {
            await using var stream = plFile.CreateReadStream();
            using var reader = new StreamReader(stream);
            return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        }

        // Live PL API (when ByMyKel publishes the folder).
        try
        {
            var pl = await client.GetStringAsync(ApiUrlPl, ct).ConfigureAwait(false);
            if (pl.Length > 1000 && pl.TrimStart().StartsWith('['))
            {
                return pl;
            }
        }
        catch
        {
            // Folder not on main yet — fall through to EN + tokens.
        }

        var enFile = _env.WebRootFileProvider.GetFileInfo(RelativeEnIndexPath);
        if (enFile.Exists && enFile.Length > 1000)
        {
            await using var stream = enFile.CreateReadStream();
            using var reader = new StreamReader(stream);
            return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        }

        foreach (var path in PhysicalCandidates("skins.index.json"))
        {
            if (File.Exists(path) && new FileInfo(path).Length > 1000)
            {
                return await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            }
        }

        return await client.GetStringAsync(ApiUrlEn, ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyDictionary<string, string>?> ReadPolishTokensAsync(
        HttpClient client,
        CancellationToken ct)
    {
        try
        {
            foreach (var path in PhysicalCandidates("csgo_polish.tokens.json"))
            {
                if (File.Exists(path) && new FileInfo(path).Length > 1000)
                {
                    return ParseTokens(await File.ReadAllTextAsync(path, ct).ConfigureAwait(false));
                }
            }

            var bundled = _env.WebRootFileProvider.GetFileInfo("weapons/bymykel/csgo_polish.tokens.json");
            if (bundled.Exists && bundled.Length > 1000)
            {
                await using var stream = bundled.CreateReadStream();
                using var reader = new StreamReader(stream);
                return ParseTokens(await reader.ReadToEndAsync(ct).ConfigureAwait(false));
            }

            var json = await client.GetStringAsync(PolishTokensUrl, ct).ConfigureAwait(false);
            TryWriteCache(Path.Combine(CacheDirectory, "csgo_polish.tokens.json"), json);
            return ParseTokens(json);
        }
        catch
        {
            return null;
        }
    }

    private static IReadOnlyDictionary<string, string>? ParseTokens(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("lang", out var lang) && lang.TryGetProperty("Tokens", out var tokens))
        {
            root = tokens;
        }
        else if (root.TryGetProperty("Tokens", out var tokens2))
        {
            root = tokens2;
        }

        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in root.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.String)
            {
                map[prop.Name] = prop.Value.GetString() ?? "";
            }
        }

        return map;
    }

    private void TryWriteCache(string path, string json)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, json);
        }
        catch
        {
            // optional
        }
    }

    private IEnumerable<string> PhysicalCandidates(string fileName)
    {
        var web = _env.WebRootPath;
        if (!string.IsNullOrWhiteSpace(web))
        {
            yield return Path.Combine(web, "weapons", "bymykel", fileName);
        }

        var content = _env.ContentRootPath;
        if (!string.IsNullOrWhiteSpace(content))
        {
            yield return Path.Combine(content, "wwwroot", "weapons", "bymykel", fileName);
        }

        var bas = AppContext.BaseDirectory;
        if (!string.IsNullOrWhiteSpace(bas))
        {
            yield return Path.Combine(bas, "wwwroot", "weapons", "bymykel", fileName);
        }
    }

    private static Dictionary<(string, int), SkinMeta> Parse(
        string json,
        IReadOnlyDictionary<string, string>? polishTokens)
    {
        var map = new Dictionary<(string, int), SkinMeta>();
        using var doc = JsonDocument.Parse(json);
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            if (!el.TryGetProperty("weapon", out var w) || !w.TryGetProperty("id", out var wid))
            {
                continue;
            }

            var weapon = wid.GetString();
            if (string.IsNullOrWhiteSpace(weapon))
            {
                continue;
            }

            if (!el.TryGetProperty("paint_index", out var piEl))
            {
                continue;
            }

            var paintText = piEl.ValueKind == JsonValueKind.Number
                ? piEl.GetRawText()
                : piEl.GetString();
            if (!int.TryParse(paintText, out var paint) || paint <= 0)
            {
                continue;
            }

            var rarityId = el.TryGetProperty("rarity", out var rar) && rar.TryGetProperty("id", out var rid)
                ? rid.GetString()
                : null;
            var image = el.TryGetProperty("image", out var img) ? img.GetString() : null;
            var patternId = el.TryGetProperty("pattern", out var pat) && pat.TryGetProperty("id", out var pid)
                ? pid.GetString()
                : null;
            var patternEn = el.TryGetProperty("pattern", out var pat2) && pat2.TryGetProperty("name", out var pn)
                ? pn.GetString()
                : null;
            var weaponName = w.TryGetProperty("name", out var wn) ? wn.GetString() : null;
            var enName = el.TryGetProperty("name", out var nm) ? nm.GetString() : null;
            var slug = ToSlug(rarityId);
            if (slug is null)
            {
                continue;
            }

            var patternPl = ResolvePolishPattern(polishTokens, patternId) ?? patternEn;
            var display = !string.IsNullOrWhiteSpace(weaponName) && !string.IsNullOrWhiteSpace(patternPl)
                ? $"{weaponName} | {patternPl}"
                : enName;

            map[(BestWeaponPerformer.Normalize(weapon), paint)] =
                new SkinMeta(slug, PolishRarity(slug), patternPl, display, image);
        }

        return map;
    }

    private static string? ResolvePolishPattern(IReadOnlyDictionary<string, string>? tokens, string? patternId)
    {
        if (tokens is null || string.IsNullOrWhiteSpace(patternId))
        {
            return null;
        }

        // Exact, then peel trailing suffixes (_v2_pearl, _pearl, …) — ByMyKel ids can be newer than Tokens.
        var id = patternId;
        while (true)
        {
            if (tokens.TryGetValue($"PaintKit_{id}_Tag", out var tag) && !string.IsNullOrWhiteSpace(tag))
            {
                return tag;
            }

            var cut = id.LastIndexOf('_');
            if (cut <= 0)
            {
                return null;
            }

            id = id[..cut];
        }
    }

    public static string? FormatSkinName(string? weaponLabel, SkinMeta? skin)
    {
        if (skin is null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(skin.EnglishName))
        {
            // Field holds the preferred display name (PL when tokens resolved).
            return skin.EnglishName;
        }

        var weapon = string.IsNullOrWhiteSpace(weaponLabel) ? null : weaponLabel.Trim();
        var pattern = string.IsNullOrWhiteSpace(skin.PatternName) ? null : skin.PatternName.Trim();
        if (weapon is not null && pattern is not null)
        {
            return $"{weapon} | {pattern}";
        }

        return pattern ?? weapon;
    }

    internal static string? ToSlug(string? rarityId) => rarityId switch
    {
        "rarity_common_weapon" => "consumer",
        "rarity_uncommon_weapon" => "industrial",
        "rarity_rare_weapon" => "milspec",
        "rarity_mythical_weapon" => "restricted",
        "rarity_legendary_weapon" => "classified",
        "rarity_ancient_weapon" => "covert",
        "rarity_ancient" => "covert",
        "rarity_contraband_weapon" => "contraband",
        "rarity_unusual" or "rarity_ancient_character" => "extraordinary",
        _ => null
    };

    internal static string? PolishRarity(string? slug) => slug switch
    {
        "consumer" => "Klasa konsumencka",
        "industrial" => "Klasa przemysłowa",
        "milspec" => "Klasa wojskowa",
        "restricted" => "Zastrzeżony",
        "classified" => "Tajny",
        "covert" => "Poufny",
        "contraband" => "Kontrabanda",
        "extraordinary" => "Nadzwyczajny",
        _ => null
    };
}

internal sealed record SkinMeta(
    string RaritySlug,
    string? RarityNamePl,
    string? PatternName,
    string? EnglishName,
    string? ImageUrl);
