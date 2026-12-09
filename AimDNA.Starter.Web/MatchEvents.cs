using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

using AimDNA.Ingest;
using AimDNA.Starter;

namespace AimDNA.Starter.Web;

internal sealed record MapAssetDto(
    string Id,
    string Name,
    string? Icon,
    string Radar,
    string? RadarLower,
    double? LowerBelow,
    double PosX,
    double PosY,
    double Scale)
{
    public string? Panorama { get; init; }
    /// <summary>Optional Wingman playable-area crop in radar pixels (1024 overview).</summary>
    public WingmanCropRect? WingmanCrop { get; init; }
    /// <summary>Nazwy miejsc (callouty) w pikselach radaru 1024 — rysowane na heatmapie i w odtwarzaczu rundy.</summary>
    public IReadOnlyList<MapCalloutDto>? Callouts { get; init; }
}

internal sealed record MapCalloutDto(string Name, double X, double Y);

internal sealed record TipLineDto(string Label, string Value, string? Icon = null);

internal sealed record TimelineItemDto(
    string Kind,
    double T,
    string Title,
    IReadOnlyList<TipLineDto> Lines,
    string? Icon,
    int? KillerX = null,
    int? KillerY = null,
    int? KillerZ = null,
    int? VictimX = null,
    int? VictimY = null,
    int? VictimZ = null);

internal sealed record TimelineClusterDto(int Lane, double T, string Kind, IReadOnlyList<TimelineItemDto> Items, string? Icon);

internal sealed record TeamRoundEconomyDto(
    int Round,
    bool IsPistol,
    string CtBuyType,
    string TBuyType,
    double CtMeanEquipment,
    double TMeanEquipment,
    int CtMeanMoney,
    int TMeanMoney,
    int CtLossStreak,
    int TLossStreak,
    int CtLossBonus,
    int TLossBonus,
    string? Winner);

internal sealed record TeamEconomyTrackDto(
    IReadOnlyList<TeamRoundEconomyDto> Rounds,
    int EcoMax,
    int SemiEcoMax,
    int FullBuyMin);

internal sealed record ScoreRowDto(
    string Name,
    bool IsLocal,
    string CurrentSide,
    int Kills,
    int Deaths,
    int Assists,
    double Adr,
    double HeadshotPercent,
    double EntryPercent,
    string? WeaponIcon,
    string? WeaponLabel,
    int WeaponKills,
    double? KastPercent = null,
    double? Impact = null,
    double? Rating20 = null,
    int OpeningKills = 0,
    int OpeningDeaths = 0,
    int ClutchWins = 0,
    int ClutchKills = 0,
    string? WeaponKey = null,
    /// <summary>
    /// CS rarity slug for scoreboard glow (consumer / industrial / milspec / restricted / classified / covert / contraband).
    /// Null until paint kit is available from demo or inventory.
    /// </summary>
    string? WeaponRarity = null,
    /// <summary>Obrazek skina najlepszej broni gracza (ByMykel CSGO-API); null = ogólna ikona broni.</summary>
    string? WeaponSkinImage = null,
    string? WeaponSkinName = null);

internal sealed record ScoreHalfDto(string Side, int FromRound, int ToRound, int Won, int Lost);

internal sealed record ScoreTeamDto(
    string StartSide,
    bool IsLocal,
    int Score,
    IReadOnlyList<ScoreHalfDto> Halves,
    IReadOnlyList<ScoreRowDto> Rows);

internal sealed record ScoreboardDto(IReadOnlyList<ScoreTeamDto> Teams, int Rounds);

/// <summary>Knows which Counter-Strike icon files were copied into wwwroot/icons/cs.</summary>
internal sealed class CsIconCatalog
{
    private readonly HashSet<string> _weapons;

    public CsIconCatalog(IWebHostEnvironment env)
    {
        var dir = Path.Combine(env.WebRootPath ?? "wwwroot", "icons", "cs", "w");
        _weapons = Directory.Exists(dir)
            ? Directory.EnumerateFiles(dir, "*.svg").Select(f => Path.GetFileNameWithoutExtension(f)!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>();
    }

    public string? Weapon(string? weapon)
    {
        if (string.IsNullOrWhiteSpace(weapon))
        {
            return null;
        }

        var name = weapon.Replace("weapon_", "", StringComparison.OrdinalIgnoreCase).ToLowerInvariant();
        if (_weapons.Contains(name))
        {
            return "ic-w-" + name;
        }

        return name.StartsWith("knife", StringComparison.Ordinal) && _weapons.Contains("knife") ? "ic-w-knife" : null;
    }
}

public sealed record RoundSummaryDto(
    int Round,
    string? Result,
    string? Side,
    double DurationSec,
    int Kills,
    int Deaths,
    int Assists,
    int Damage,
    int Shots,
    /// <summary>Strona, która wygrała rundę: "CT" / "T" (null, gdy nieznana).</summary>
    string? WinnerSide = null,
    /// <summary>Jak skończyła się runda: elimination / bomb / defuse / time (null, gdy nieznane).</summary>
    string? EndReason = null);

/// <summary>CS Rating lokalnego gracza z kontrolera w demie (Premier) albo ranga mapy (Competitive).</summary>
public sealed record PlayerRankDto(int Rating, int RankType, int Wins)
{
    public bool IsPremier => RankType == 11 || (RankType == 0 && Rating > 1000);
}

internal sealed record RoundTimelineDto(
    RoundSummaryDto Summary,
    IReadOnlyList<TimelineClusterDto> Clusters,
    IReadOnlyList<int> RulerSeconds);

internal sealed record HeatPointDto(string K, int X, int Y, int Z, int R, string? W, string? T);

internal sealed record HeatPathPointDto(int X, int Y, int Z, int? T);

internal sealed record HeatPathDto(string K, int R, IReadOnlyList<HeatPathPointDto> P, string? T);

internal sealed record HeatFlashDto(
    int X, int Y, int Z, int R, int Tick,
    int Enemies, int Mates, double EnemyBlind, double MateBlind, bool Hit, string? T);

internal sealed record FlashEfficiencyDto(
    int FlashesThrown,
    int FlashesWithEnemyBlind,
    int EnemyBlindHits,
    int TeammateBlindHits,
    double EnemyBlindSeconds,
    double TeammateBlindSeconds,
    double EnemyBlindPerFlash,
    IReadOnlyList<FlashEfficiencyRowDto> Rows);

internal sealed record FlashEfficiencyRowDto(
    int Round,
    int Enemies,
    int Mates,
    double EnemyBlind,
    double MateBlind,
    bool Hit);

internal sealed record HeatmapDto(
    string MapName,
    MapAssetDto? Map,
    IReadOnlyList<int> Rounds,
    int PointCount,
    string PointsJson,
    string TrajectoriesJson = "[]",
    string FlashesJson = "[]",
    FlashEfficiencyDto? FlashEfficiency = null);

internal sealed class MapCatalogService
{
    private readonly Dictionary<string, MapAssetDto> _maps = new(StringComparer.OrdinalIgnoreCase);

    public MapCatalogService(IWebHostEnvironment env)
    {
        var path = Path.Combine(env.WebRootPath ?? "wwwroot", "maps", "maps.json");
        if (!File.Exists(path))
        {
            return;
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        foreach (var entry in doc.RootElement.EnumerateObject())
        {
            var o = entry.Value;
            WingmanCropRect? crop = null;
            if (o.TryGetProperty("wingmanCrop", out var wc) && wc.ValueKind == JsonValueKind.Object)
            {
                crop = new WingmanCropRect(
                    wc.TryGetProperty("x", out var cx) ? cx.GetDouble() : 0,
                    wc.TryGetProperty("y", out var cy) ? cy.GetDouble() : 0,
                    wc.TryGetProperty("w", out var cw) ? cw.GetDouble() : 0,
                    wc.TryGetProperty("h", out var ch) ? ch.GetDouble() : 0);
                if (!crop.IsValid)
                {
                    crop = null;
                }
            }

            _maps[entry.Name] = new MapAssetDto(
                entry.Name,
                o.GetProperty("name").GetString() ?? entry.Name,
                o.TryGetProperty("icon", out var icon) ? icon.GetString() : null,
                o.GetProperty("radar").GetString() ?? "",
                o.TryGetProperty("radarLower", out var lower) ? lower.GetString() : null,
                o.TryGetProperty("lowerBelow", out var below) ? below.GetDouble() : null,
                o.GetProperty("posX").GetDouble(),
                o.GetProperty("posY").GetDouble(),
                o.GetProperty("scale").GetDouble())
            {
                Panorama = o.TryGetProperty("panorama", out var pano) ? pano.GetString() : null,
                WingmanCrop = crop,
                Callouts = ReadCallouts(o)
            };
        }
    }

    public MapAssetDto? Get(string? mapName) =>
        !string.IsNullOrWhiteSpace(mapName) && _maps.TryGetValue(mapName, out var map) ? map : null;

    private static IReadOnlyList<MapCalloutDto>? ReadCallouts(JsonElement o)
    {
        if (!o.TryGetProperty("callouts", out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var list = new List<MapCalloutDto>();
        foreach (var c in arr.EnumerateArray())
        {
            if (c.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } name
                && c.TryGetProperty("x", out var x) && c.TryGetProperty("y", out var y))
            {
                list.Add(new MapCalloutDto(name, x.GetDouble(), y.GetDouble()));
            }
        }

        return list.Count > 0 ? list : null;
    }

    /// <summary>
    /// Nazwa mapy do wyświetlenia — ta sama co na dashboardzie (z maps.json, np. „Dust II”). Przyjmuje id z dema
    /// („de_dust2”), a także starsze zapisy w bazie („Dust2”, „dust2”); bez wpisu w katalogu zwraca id bez prefiksu.
    /// </summary>
    public string? DisplayName(string? mapName)
    {
        if (string.IsNullOrWhiteSpace(mapName))
        {
            return mapName;
        }

        var raw = mapName.Trim();
        if (Get(raw) is { } direct)
        {
            return direct.Name;
        }

        var bare = raw.Replace(" ", "", StringComparison.Ordinal);
        foreach (var prefix in new[] { "de_", "cs_", "ar_" })
        {
            if (Get(prefix + bare) is { } prefixed)
            {
                return prefixed.Name;
            }
        }

        foreach (var m in _maps.Values)
        {
            if (string.Equals(m.Name.Replace(" ", "", StringComparison.Ordinal), bare, StringComparison.OrdinalIgnoreCase))
            {
                return m.Name;
            }
        }

        var idx = raw.IndexOf('_');
        var tail = idx is > 0 and < 4 ? raw[(idx + 1)..] : raw;
        return tail.Length == 0 ? raw : char.ToUpperInvariant(tail[0]) + tail[1..];
    }
}

/// <summary>Builds the round timelines and heatmap points for the local player from the parsed demo.</summary>
internal sealed class MatchEventsService
{
    private static readonly JsonSerializerOptions PointJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static readonly HashSet<string> NonGunWeapons = new(StringComparer.OrdinalIgnoreCase)
    {
        "weapon_knife", "weapon_c4", "weapon_flashbang", "weapon_hegrenade", "weapon_smokegrenade",
        "weapon_molotov", "weapon_incgrenade", "weapon_decoy", "weapon_unknown"
    };

    private static readonly Dictionary<string, string> WeaponNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["weapon_ak47"] = "AK-47", ["weapon_m4a1"] = "M4A4", ["weapon_m4a1_silencer"] = "M4A1-S",
        ["weapon_awp"] = "AWP", ["weapon_ssg08"] = "SSG 08", ["weapon_scar20"] = "SCAR-20",
        ["weapon_g3sg1"] = "G3SG1", ["weapon_aug"] = "AUG", ["weapon_sg556"] = "SG 553",
        ["weapon_famas"] = "FAMAS", ["weapon_galilar"] = "Galil AR", ["weapon_deagle"] = "Desert Eagle",
        ["weapon_usp_silencer"] = "USP-S", ["weapon_hkp2000"] = "P2000", ["weapon_glock"] = "Glock-18",
        ["weapon_p250"] = "P250", ["weapon_fiveseven"] = "Five-SeveN", ["weapon_tec9"] = "Tec-9",
        ["weapon_cz75a"] = "CZ75-Auto", ["weapon_elite"] = "Dual Berettas", ["weapon_revolver"] = "R8 Revolver",
        ["weapon_mp9"] = "MP9", ["weapon_mac10"] = "MAC-10", ["weapon_mp7"] = "MP7", ["weapon_mp5sd"] = "MP5-SD",
        ["weapon_ump45"] = "UMP-45", ["weapon_p90"] = "P90", ["weapon_bizon"] = "PP-Bizon",
        ["weapon_nova"] = "Nova", ["weapon_xm1014"] = "XM1014", ["weapon_mag7"] = "MAG-7",
        ["weapon_sawedoff"] = "Sawed-Off", ["weapon_m249"] = "M249", ["weapon_negev"] = "Negev",
        ["weapon_taser"] = "Zeus x27", ["weapon_knife"] = "Nóż", ["weapon_hegrenade"] = "Granat HE",
        ["weapon_molotov"] = "Molotov", ["weapon_incgrenade"] = "Incendiary", ["weapon_inferno"] = "Ogień",
        ["weapon_flashbang"] = "Flashbang", ["weapon_smokegrenade"] = "Smoke", ["weapon_decoy"] = "Decoy",
        ["weapon_c4"] = "C4"
    };

    private readonly FeaturesCatalogService _catalog;
    private readonly MapCatalogService _maps;
    private readonly CsIconCatalog _icons;
    private readonly SkinMetaCache _skins;
    private readonly ConcurrentDictionary<string, (string Stamp, MatchModel Model)> _cache = new();

    public MatchEventsService(
        FeaturesCatalogService catalog,
        MapCatalogService maps,
        CsIconCatalog icons,
        SkinMetaCache skins)
    {
        _catalog = catalog;
        _maps = maps;
        _icons = icons;
        _skins = skins;
    }

    private static readonly JsonSerializerOptions PathJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private TipLineDto WeaponLine(string? weapon, string label = "Broń") =>
        new(label, WeaponLabel(weapon), _icons.Weapon(weapon));

    public MapAssetDto? GetMap(string sessionId)
    {
        var bundle = _catalog.GetBundle(sessionId);
        return _maps.Get(bundle?.Parsed?.MapName ?? bundle?.Features.MapName);
    }

    public IReadOnlyList<RoundSummaryDto> GetRounds(string sessionId) =>
        GetModel(sessionId)?.Rounds.Select(r => r.Summary).ToList() ?? new List<RoundSummaryDto>();

    public RoundTimelineDto? GetRoundTimeline(string sessionId, int round)
    {
        var r = GetModel(sessionId)?.Rounds.FirstOrDefault(x => x.Summary.Round == round);
        return r is null ? null : new RoundTimelineDto(r.Summary, r.Clusters, r.Ruler);
    }

    /// <summary>Team buy classes + loss-bonus tracker from economy snapshots (Phase 3).</summary>
    public TeamEconomyTrackDto? GetTeamEconomy(string sessionId)
    {
        var bundle = _catalog.GetBundle(sessionId);
        var p = bundle?.Parsed;
        if (p?.EconomySnapshots is not { Count: > 0 } snaps)
        {
            return null;
        }

        var snapshots = snaps
            .Select(s => new TeamEconomySnapshot(
                s.RoundIndex,
                (s.PlayerEconomy ?? new List<ParsedEconomyEntryJson>())
                    .Where(e => e.Team is "Terrorist" or "CounterTerrorist")
                    .Select(e => new TeamEconomyPlayer(e.SteamId, e.Team!, e.Money, e.EquipmentValue))
                    .ToList()))
            .ToList();
        var ends = (p.RoundEndEvents ?? new List<ParsedRoundEndJson>())
            .Select(e => new TeamRoundEnd(e.RoundIndex, e.Winner))
            .ToList();
        var rounds = TeamEconomy.Build(snapshots, ends)
            .Select(r => new TeamRoundEconomyDto(
                r.Round, r.IsPistol, r.CtBuyType, r.TBuyType,
                r.CtMeanEquipment, r.TMeanEquipment, r.CtMeanMoney, r.TMeanMoney,
                r.CtLossStreak, r.TLossStreak, r.CtLossBonus, r.TLossBonus, r.Winner))
            .ToList();
        return rounds.Count == 0
            ? null
            : new TeamEconomyTrackDto(
                rounds,
                TeamEconomy.EcoMaxEquipment,
                TeamEconomy.SemiEcoMaxEquipment,
                TeamEconomy.FullBuyMinEquipment);
    }

    public HeatmapDto? GetHeatmap(string sessionId)
    {
        var bundle = _catalog.GetBundle(sessionId);
        var model = GetModel(sessionId);
        if (bundle is null || model is null)
        {
            return null;
        }

        var mapName = bundle.Parsed?.MapName ?? bundle.Features.MapName ?? "";
        var flash = model.Flash;
        FlashEfficiencyDto? flashDto = null;
        if (flash is not null)
        {
            flashDto = new FlashEfficiencyDto(
                flash.FlashesThrown,
                flash.FlashesWithEnemyBlind,
                flash.EnemyBlindHits,
                flash.TeammateBlindHits,
                Math.Round(flash.EnemyBlindSeconds, 2),
                Math.Round(flash.TeammateBlindSeconds, 2),
                flash.FlashesThrown > 0
                    ? Math.Round(flash.EnemyBlindSeconds / flash.FlashesThrown, 2)
                    : 0,
                flash.Markers.Select(m => new FlashEfficiencyRowDto(
                    m.Round, m.EnemiesFlashed, m.TeammatesFlashed,
                    Math.Round(m.EnemyBlindSeconds, 2), Math.Round(m.TeammateBlindSeconds, 2), m.HitEnemy)).ToList());
        }

        return new HeatmapDto(
            mapName,
            _maps.Get(mapName),
            model.Rounds.Select(r => r.Summary.Round).ToList(),
            model.Heat.Count,
            JsonSerializer.Serialize(model.Heat, PointJson),
            JsonSerializer.Serialize(model.Paths, PathJson),
            JsonSerializer.Serialize(model.FlashMarkers, PathJson),
            flashDto);
    }

    /// <summary>
    /// Groups players into the two teams by their starting side so the half-time side swap does not mix them up.
    /// </summary>
    public ScoreboardDto? GetScoreboard(string sessionId)
    {
        var bundle = _catalog.GetBundle(sessionId);
        var p = bundle?.Parsed;
        if (bundle is null || p?.EconomySnapshots is not { Count: > 0 } snaps || p.RoundEndEvents is not { Count: > 0 } ends)
        {
            return null;
        }

        var localSteam = bundle.Features.LocalPlayerSteamId;
        var ordered = snaps.OrderBy(s => s.RoundIndex).ToList();
        const string T = "Terrorist";
        const string CT = "CounterTerrorist";

        var group = new Dictionary<ulong, int>();
        var sideOfGroup0 = new Dictionary<int, string>();
        foreach (var snap in ordered)
        {
            var entries = (snap.PlayerEconomy ?? new List<ParsedEconomyEntryJson>())
                .Where(x => x.Team is T or CT).ToList();
            if (group.Count == 0)
            {
                foreach (var e in entries)
                {
                    group[e.SteamId] = e.Team == T ? 0 : 1;
                }
            }

            var votes = entries.Where(x => group.TryGetValue(x.SteamId, out var g) && g == 0)
                .GroupBy(x => x.Team!).OrderByDescending(g => g.Count()).FirstOrDefault();
            if (votes is not null)
            {
                sideOfGroup0[snap.RoundIndex] = votes.Key;
            }

            foreach (var e in entries.Where(x => !group.ContainsKey(x.SteamId)))
            {
                group[e.SteamId] = sideOfGroup0.TryGetValue(snap.RoundIndex, out var s0) && e.Team == s0 ? 0 : 1;
            }
        }

        var scores = new[] { 0, 0 };
        var halves = new List<ScoreHalfDto>[] { new(), new() };
        string? segSide = null;
        var segFrom = 0;
        var segWon = new[] { 0, 0 };
        var roundNumbers = new List<int>();

        void CloseSegment(int toRound)
        {
            if (segSide is null)
            {
                return;
            }

            var other = segSide == T ? CT : T;
            halves[0].Add(new ScoreHalfDto(SideLabel(segSide)!, segFrom, toRound, segWon[0], segWon[1]));
            halves[1].Add(new ScoreHalfDto(SideLabel(other)!, segFrom, toRound, segWon[1], segWon[0]));
        }

        foreach (var end in ends.OrderBy(x => x.RoundIndex))
        {
            if (!sideOfGroup0.TryGetValue(end.RoundIndex, out var side0) || end.Winner is not (T or CT))
            {
                continue;
            }

            if (side0 != segSide)
            {
                CloseSegment(roundNumbers.Count > 0 ? roundNumbers[^1] : end.RoundIndex);
                segSide = side0;
                segFrom = end.RoundIndex;
                segWon = new[] { 0, 0 };
            }

            var winner = end.Winner == side0 ? 0 : 1;
            scores[winner]++;
            segWon[winner]++;
            roundNumbers.Add(end.RoundIndex);
        }

        if (roundNumbers.Count == 0)
        {
            return null;
        }

        CloseSegment(roundNumbers[^1]);

        var names = p.Players?.Where(x => x.SteamId.HasValue)
            .GroupBy(x => x.SteamId!.Value).ToDictionary(g => g.Key, g => g.First().Name ?? "?")
            ?? new Dictionary<ulong, string>();
        var profiles = p.BehavioralProfiles?.GroupBy(x => x.PlayerName)
            .ToDictionary(g => g.Key, g => g.First()) ?? new Dictionary<string, ParsedPlayerProfileJson>();
        var combat = p.CombatEvents ?? new List<ParsedCombatJson>();
        var deaths = combat.Where(e => e.EventType == "player_death").ToList();
        var extras = DemoPlayerRoundMetrics.Compute(p);

        var rows = new[] { new List<ScoreRowDto>(), new List<ScoreRowDto>() };
        foreach (var (steam, g) in group)
        {
            var name = names.TryGetValue(steam, out var n) ? n : null;
            if (name is null || !profiles.TryGetValue(name, out var prof))
            {
                continue;
            }

            var assists = deaths.Count(e => e.AssisterSteamId == steam);
            var top = deaths.Where(e => e.AttackerSteamId == steam && e.VictimSteamId != steam
                                        && !string.IsNullOrWhiteSpace(e.Weapon)
                                        && !string.Equals(e.Weapon, "weapon_world", StringComparison.OrdinalIgnoreCase))
                .GroupBy(e => e.Weapon!).OrderByDescending(x => x.Count()).FirstOrDefault();

            extras.TryGetValue(steam, out var metric);
            var rounds = metric?.Rounds > 0 ? metric.Rounds : roundNumbers.Count;
            var killCount = metric?.Kills > 0 ? metric.Kills : prof.Kills;
            var deathCount = metric?.Deaths > 0 || metric is { Rounds: > 0 } ? metric!.Deaths : prof.Deaths;
            var assistCount = metric?.Assists > 0 ? metric.Assists : assists;
            if (metric is { Assists: 0 } && assists > 0)
            {
                assistCount = assists;
            }

            HltvRatingBreakdown? rating = null;
            if (rounds > 0)
            {
                rating = HltvRating.Compute(
                    rounds,
                    killCount,
                    deathCount,
                    assistCount,
                    prof.Adr,
                    metric?.KastRate,
                    metric?.OpeningKills ?? 0,
                    metric?.OpeningDeaths ?? 0,
                    metric?.ClutchWins ?? 0,
                    metric?.ClutchKills ?? 0);
            }

            var topKey = top?.Key;
            var paint = TopPaintKit(steam, topKey, top, p.WeaponSkinUsages);
            var topSkin = _skins.TryGet(topKey, paint);
            var rarity = topSkin?.RaritySlug;
            rows[g].Add(new ScoreRowDto(name, steam == localSteam, SideLabel(prof.Team) ?? "—", prof.Kills, prof.Deaths,
                assistCount, prof.Adr, prof.HeadshotPercent, prof.EntryIndexPercent,
                topKey is null ? null : _icons.Weapon(topKey), topKey is null ? null : WeaponLabel(topKey),
                top?.Count() ?? 0,
                rating?.KastPercent,
                rating?.SituationalImpact,
                rating?.Rating20,
                rating?.OpeningKills ?? 0,
                rating?.OpeningDeaths ?? 0,
                rating?.ClutchWins ?? 0,
                rating?.ClutchKills ?? 0,
                topKey,
                rarity,
                topSkin?.ImageUrl,
                topKey is null ? null : SkinMetaCache.FormatSkinName(WeaponLabel(topKey), topSkin)));
        }

        var teams = Enumerable.Range(0, 2)
            .Select(g => new ScoreTeamDto(g == 0 ? "T" : "CT",
                rows[g].Any(r => r.IsLocal), scores[g], halves[g],
                rows[g].OrderByDescending(r => r.Adr).ToList()))
            .OrderByDescending(t => t.IsLocal)
            .ToList();
        return new ScoreboardDto(teams, roundNumbers.Count);
    }

    private MatchModel? GetModel(string sessionId)
    {
        var bundle = _catalog.GetBundle(sessionId);
        if (bundle?.Parsed is null)
        {
            return null;
        }

        if (_cache.TryGetValue(sessionId, out var hit) && hit.Stamp == bundle.Stamp)
        {
            return hit.Model;
        }

        var model = Build(bundle);
        // Only cache after skin meta is ready so rarity glow is not frozen as null forever.
        if (model is not null && _skins.IsReady)
        {
            _cache[sessionId] = (bundle.Stamp, model);
        }

        return model;
    }

    private MatchModel? Build(FeaturesCatalogService.FeatureBundle bundle)
    {
        var p = bundle.Parsed!;
        var localSteam = bundle.Features.LocalPlayerSteamId;
        if (localSteam is null || p.RoundEndEvents is not { Count: > 0 })
        {
            return null;
        }

        var tickRate = p.TickRate > 0 ? p.TickRate : 64;
        var localName = p.Players?.FirstOrDefault(x => x.SteamId == localSteam)?.Name
                        ?? bundle.Features.LocalPlayerName ?? "Ty";
        var roundStarts = p.RoundStartTicks ?? new List<int>();
        var rounds = new List<RoundModel>();
        var heat = new List<HeatPointDto>();
        var roundRanges = new List<(int Round, int T0, int T1, Dictionary<int, string> TeamByUser, string? LocalSide)>();

        foreach (var end in p.RoundEndEvents.OrderBy(x => x.RoundIndex))
        {
            var number = end.RoundIndex;
            var snapshot = p.EconomySnapshots?.FirstOrDefault(s => s.RoundIndex == number);
            var t0 = snapshot?.Tick ?? (number >= 1 && number <= roundStarts.Count ? roundStarts[number - 1] : 0);
            var t1 = end.Tick;
            if (t1 <= t0)
            {
                continue;
            }

            var teamByUser = new Dictionary<int, string>();
            string? localSide = null;
            foreach (var entry in snapshot?.PlayerEconomy ?? new List<ParsedEconomyEntryJson>())
            {
                if (entry.Team is null)
                {
                    continue;
                }

                teamByUser[entry.UserId] = entry.Team;
                if (entry.SteamId == localSteam)
                {
                    localSide = entry.Team;
                }
            }

            bool IsMate(int? userId) =>
                localSide is not null && userId is int id && teamByUser.TryGetValue(id, out var team) && team == localSide;

            bool InRound(int tick) => tick >= t0 && tick <= t1;
            double At(int tick) => Math.Round((tick - t0) / tickRate, 2);
            roundRanges.Add((number, t0, t1, teamByUser, localSide));

            var duration = (t1 - t0) / tickRate;
            var items = new List<(int Lane, TimelineItemDto Item)>();
            int kills = 0, deaths = 0, assists = 0, damage = 0, shots = 0;

            foreach (var e in p.CombatEvents ?? new List<ParsedCombatJson>())
            {
                if (!InRound(e.Tick))
                {
                    continue;
                }

                var attackerIsLocal = e.AttackerSteamId == localSteam;
                var victimIsLocal = e.VictimSteamId == localSteam;
                var t = At(e.Tick);

                if (e.EventType == "player_death")
                {
                    var flags = KillFlags(e);
                    var dist = Distance(e);
                    if (attackerIsLocal && !victimIsLocal)
                    {
                        kills++;
                        var lines = new List<TipLineDto>
                        {
                            new("Ofiara", e.VictimName ?? "—"),
                            WeaponLine(e.Weapon)
                        };
                        AddCommon(lines, e.IsHeadshot == true, dist, flags);
                        items.Add((4, new TimelineItemDto("kill", t, e.IsHeadshot == true ? "Zabójstwo (HS)" : "Zabójstwo", lines,
                            e.IsHeadshot == true ? "ic-dn-icon_headshot" : "ic-ui-kill",
                            Pos(e.AttackerX), Pos(e.AttackerY), Pos(e.AttackerZ),
                            Pos(e.VictimX), Pos(e.VictimY), Pos(e.VictimZ))));
                        AddHeat(heat, "kill", e.AttackerX, e.AttackerY, e.AttackerZ, number, e.Weapon,
                            $"R{number} · Zabójstwo: {e.VictimName} · {WeaponLabel(e.Weapon)}{(e.IsHeadshot == true ? " · HS" : "")}");
                        AddHeat(heat, "target", e.VictimX, e.VictimY, e.VictimZ, number, e.Weapon,
                            $"R{number} · Trafiony: {e.VictimName} · {WeaponLabel(e.Weapon)}");
                    }
                    else if (victimIsLocal)
                    {
                        deaths++;
                        var lines = new List<TipLineDto>
                        {
                            new("Zabił", e.AttackerName ?? "—"),
                            WeaponLine(e.Weapon)
                        };
                        AddCommon(lines, e.IsHeadshot == true, dist, flags);
                        items.Add((4, new TimelineItemDto("death", t, "Śmierć", lines, "ic-ui-map_death",
                            Pos(e.AttackerX), Pos(e.AttackerY), Pos(e.AttackerZ),
                            Pos(e.VictimX), Pos(e.VictimY), Pos(e.VictimZ))));
                        AddHeat(heat, "death", e.VictimX, e.VictimY, e.VictimZ, number, e.Weapon,
                            $"R{number} · Śmierć: {e.AttackerName ?? "—"} · {WeaponLabel(e.Weapon)}{(e.IsHeadshot == true ? " · HS" : "")}");
                    }

                    if (e.AssisterSteamId == localSteam)
                    {
                        assists++;
                        items.Add((4, new TimelineItemDto("assist", t, "Asysta", new List<TipLineDto>
                        {
                            new("Zabójca", e.AttackerName ?? "—"),
                            new("Ofiara", e.VictimName ?? "—"),
                            new("Rodzaj", e.AssistedFlash == true ? "asysta z flasha" : "obrażenia"),
                            WeaponLine(e.Weapon)
                        }, e.AssistedFlash == true ? "ic-w-flashbang_assist" : "ic-ui-stat_assists")));
                    }
                }
                else if (e.EventType == "player_hurt" && (e.Damage ?? 0) > 0)
                {
                    if (attackerIsLocal && !victimIsLocal && !IsMate(e.VictimUserId))
                    {
                        damage += e.Damage!.Value;
                        items.Add((1, new TimelineItemDto("dmg_out", t, "Zadane obrażenia", new List<TipLineDto>
                        {
                            new("Cel", e.VictimName ?? "—"),
                            new("Obrażenia", $"{e.Damage} HP"),
                            new("Trafienie", HitGroupLabel(e.HitGroup)),
                            WeaponLine(e.Weapon)
                        }, "ic-ui-crosshair")));
                    }
                    else if (victimIsLocal && !(IsMate(e.AttackerUserId) && !attackerIsLocal))
                    {
                        items.Add((1, new TimelineItemDto("dmg_in", t, "Otrzymane obrażenia", new List<TipLineDto>
                        {
                            new("Od", e.AttackerName ?? "środowisko"),
                            new("Obrażenia", $"{e.Damage} HP"),
                            new("Trafienie", HitGroupLabel(e.HitGroup)),
                            WeaponLine(e.Weapon)
                        }, "ic-ui-health")));
                    }
                }
            }

            foreach (var f in p.WeaponFireEvents ?? new List<ParsedFireJson>())
            {
                if (f.SteamId != localSteam || !InRound(f.Tick) || IsNonGun(f.Weapon))
                {
                    continue;
                }

                shots++;
                items.Add((0, new TimelineItemDto("shot", At(f.Tick), "Strzał", new List<TipLineDto>
                {
                    WeaponLine(f.Weapon)
                }, _icons.Weapon(f.Weapon))));
                AddHeat(heat, "shot", f.X, f.Y, f.Z, number, f.Weapon, $"R{number} · Strzał: {WeaponLabel(f.Weapon)}");
            }

            foreach (var u in p.UtilityEvents ?? new List<ParsedUtilityJson>())
            {
                if (u.EventType != "flash_effect" || !InRound(u.Tick))
                {
                    continue;
                }

                var dur = (u.EffectDurationSeconds ?? 0).ToString("F1", CultureInfo.InvariantCulture) + " s";
                if (u.VictimSteamId == localSteam)
                {
                    var mate = IsMate(u.ThrowerUserId) && u.ThrowerSteamId != localSteam;
                    items.Add((3, new TimelineItemDto("blind", At(u.Tick), "Oślepienie", new List<TipLineDto>
                    {
                        new("Rzucił", (u.ThrowerName ?? "—") + (mate ? " (sojusznik)" : u.ThrowerSteamId == localSteam ? " (Ty)" : "")),
                        new("Czas", dur)
                    }, "ic-dn-blind_kill")));
                }
                else if (u.ThrowerSteamId == localSteam)
                {
                    var mate = IsMate(u.VictimUserId);
                    items.Add((3, new TimelineItemDto("blind_out", At(u.Tick),
                        mate ? "Oślepiony sojusznik" : "Oślepiony przeciwnik", new List<TipLineDto>
                        {
                            new("Cel", u.VictimName ?? "—"),
                            new("Czas", dur)
                        }, "ic-w-flashbang_assist")));
                }
            }

            foreach (var g in p.GrenadeEvents ?? new List<ParsedGrenadeJson>())
            {
                if (g.EventType != "throw" || g.ThrowerSteamId != localSteam || !InRound(g.Tick))
                {
                    continue;
                }

                var isFlash = string.Equals(g.GrenadeType, "weapon_flashbang", StringComparison.OrdinalIgnoreCase);
                items.Add((2, new TimelineItemDto(isFlash ? "flash" : "nade", At(g.Tick),
                    isFlash ? "Rzucony flash" : "Rzucony granat", new List<TipLineDto>
                    {
                        WeaponLine(g.GrenadeType, "Typ")
                    }, _icons.Weapon(g.GrenadeType))));
            }

            foreach (var o in p.ObjectiveEvents ?? new List<ParsedObjectiveJson>())
            {
                var title = o.EventType switch
                {
                    "bomb_planted" => "Podłożenie bomby",
                    "bomb_defused" => "Rozbrojenie bomby",
                    "bomb_exploded" => "Eksplozja bomby",
                    _ => null
                };
                if (title is null || !InRound(o.Tick))
                {
                    continue;
                }

                var lines = new List<TipLineDto>();
                if (o.EventType != "bomb_exploded" && !string.IsNullOrWhiteSpace(o.PlayerName))
                {
                    lines.Add(new TipLineDto("Gracz", o.PlayerName + (o.PlayerSteamId == localSteam ? " (Ty)" : "")));
                }

                if (!string.IsNullOrWhiteSpace(o.Site))
                {
                    lines.Add(new TipLineDto("Bombsite", o.Site!));
                }

                var bombIcon = o.EventType switch
                {
                    "bomb_planted" => "ic-ui-bomb_c4",
                    "bomb_defused" => "ic-ui-map_defuse",
                    _ => "ic-ui-bomb"
                };
                items.Add((5, new TimelineItemDto("bomb", At(o.Tick), title, lines, bombIcon)));
            }

            string? result = null;
            if (localSide is not null && !string.IsNullOrWhiteSpace(end.Winner))
            {
                result = end.Winner == localSide ? "Wygrana" : "Przegrana";
            }

            var summary = new RoundSummaryDto(number, result, SideLabel(localSide), Math.Round(duration, 1),
                kills, deaths, assists, damage, shots,
                SideLabel(end.Winner), RoundEndReason(end, p, teamByUser, InRound));
            var clusters = Cluster(items, duration);
            rounds.Add(new RoundModel(summary, clusters, Ruler(duration)));
        }

        if (rounds.Count == 0)
        {
            return null;
        }

        int? RoundOf(int tick)
        {
            foreach (var r in roundRanges)
            {
                if (tick >= r.T0 && tick <= r.T1)
                {
                    return r.Round;
                }
            }

            return null;
        }

        bool MateAt(int tick, int? userId)
        {
            foreach (var r in roundRanges)
            {
                if (tick < r.T0 || tick > r.T1 || r.LocalSide is null || userId is not int id)
                {
                    continue;
                }

                return r.TeamByUser.TryGetValue(id, out var team) && team == r.LocalSide;
            }

            return false;
        }

        var pathInputs = (p.GrenadeEvents ?? new List<ParsedGrenadeJson>())
            .Where(g => g.ThrowerSteamId == localSteam)
            .Select(g => new GrenadeThrowOrPath(
                g.EventType,
                g.Tick,
                g.GrenadeType,
                g.ThrowerSteamId,
                g.ThrowerName,
                g.Trajectory?.Select(t => new GrenadePathPoint(t.X, t.Y, t.Z, t.Tick)).ToList()))
            .ToList();
        var trajectories = GrenadeRadar.BuildTrajectories(pathInputs, RoundOf);
        var paths = trajectories.Select(t => new HeatPathDto(
            t.Layer,
            t.Round,
            t.Points.Select(pt => new HeatPathPointDto(
                (int)Math.Round(pt.X), (int)Math.Round(pt.Y), (int)Math.Round(pt.Z), pt.Tick)).ToList(),
            $"R{t.Round} · {WeaponLabel(t.GrenadeType)} · {t.Points.Count} pkt")).ToList();

        var flashReport = GrenadeRadar.BuildFlashEfficiency(
            (p.GrenadeEvents ?? new List<ParsedGrenadeJson>())
                .Select(g => new GrenadeDetonation(g.EventType, g.Tick, g.ThrowerSteamId, g.X, g.Y, g.Z)),
            (p.UtilityEvents ?? new List<ParsedUtilityJson>())
                .Where(u => u.EventType == "flash_effect")
                .Select(u => new FlashEffect(
                    u.Tick, u.ThrowerSteamId, u.VictimSteamId, u.VictimUserId, u.EffectDurationSeconds,
                    MateAt(u.Tick, u.VictimUserId))),
            localSteam.Value,
            RoundOf);
        var flashMarkers = flashReport.Markers.Select(m => new HeatFlashDto(
            (int)Math.Round(m.X), (int)Math.Round(m.Y), (int)Math.Round(m.Z),
            m.Round, m.Tick, m.EnemiesFlashed, m.TeammatesFlashed,
            Math.Round(m.EnemyBlindSeconds, 2), Math.Round(m.TeammateBlindSeconds, 2), m.HitEnemy,
            $"R{m.Round} · flash · wrogowie {m.EnemiesFlashed} ({m.EnemyBlindSeconds:0.0}s)" +
            (m.TeammatesFlashed > 0 ? $" · soj. {m.TeammatesFlashed}" : ""))).ToList();

        return new MatchModel(rounds, heat, paths, flashMarkers, flashReport);
    }

    private static List<TimelineClusterDto> Cluster(List<(int Lane, TimelineItemDto Item)> items, double duration)
    {
        var gap = Math.Max(0.15, duration / 60.0);
        var clusters = new List<TimelineClusterDto>();
        foreach (var lane in items.GroupBy(x => x.Lane).OrderBy(g => g.Key))
        {
            var ordered = lane.Select(x => x.Item).OrderBy(x => x.T).ToList();
            var current = new List<TimelineItemDto>();
            foreach (var item in ordered)
            {
                if (current.Count > 0 && item.T - current[^1].T > gap)
                {
                    clusters.Add(MakeCluster(lane.Key, current));
                    current = new List<TimelineItemDto>();
                }

                current.Add(item);
            }

            if (current.Count > 0)
            {
                clusters.Add(MakeCluster(lane.Key, current));
            }
        }

        return clusters;
    }

    private static TimelineClusterDto MakeCluster(int lane, List<TimelineItemDto> items)
    {
        var lead = items.OrderBy(i => KindPriority(i.Kind)).First();
        return new TimelineClusterDto(lane, items[0].T, lead.Kind, items, lead.Icon);
    }

    private static int KindPriority(string kind) => kind switch
    {
        "kill" => 0, "death" => 1, "assist" => 2, "bomb" => 0, "dmg_out" => 0, "dmg_in" => 1,
        "blind" => 0, "blind_out" => 1, "flash" => 0, _ => 5
    };

    private static List<int> Ruler(double duration)
    {
        var step = duration > 70 ? 10 : 5;
        var list = new List<int>();
        for (var s = 0; s <= duration; s += step)
        {
            list.Add(s);
        }

        return list;
    }

    private static void AddCommon(List<TipLineDto> lines, bool headshot, double? dist, string flags)
    {
        if (headshot)
        {
            lines.Add(new TipLineDto("Trafienie", "Headshot"));
        }

        if (dist.HasValue)
        {
            lines.Add(new TipLineDto("Dystans", dist.Value.ToString("F1", CultureInfo.InvariantCulture) + " m"));
        }

        if (flags.Length > 0)
        {
            lines.Add(new TipLineDto("Okoliczności", flags));
        }
    }

    private static string KillFlags(ParsedCombatJson e)
    {
        var parts = new List<string>();
        if (e.IsWallbang == true)
        {
            parts.Add("przez ścianę");
        }

        if (e.IsNoScope == true)
        {
            parts.Add("bez celownika");
        }

        if (e.IsThroughSmoke == true)
        {
            parts.Add("przez dym");
        }

        if (e.AttackerBlind == true)
        {
            parts.Add("zabójca oślepiony");
        }

        return string.Join(", ", parts);
    }

    private static double? Distance(ParsedCombatJson e)
    {
        if (e.AttackerX is null || e.AttackerY is null || e.VictimX is null || e.VictimY is null)
        {
            return null;
        }

        var dx = e.AttackerX.Value - e.VictimX.Value;
        var dy = e.AttackerY.Value - e.VictimY.Value;
        var dz = (e.AttackerZ ?? 0) - (e.VictimZ ?? 0);
        return Math.Sqrt(dx * dx + dy * dy + dz * dz) * 0.0254;
    }

    private static void AddHeat(List<HeatPointDto> heat, string kind, double? x, double? y, double? z, int round,
        string? weapon, string text)
    {
        if (x is null || y is null)
        {
            return;
        }

        heat.Add(new HeatPointDto(kind, (int)Math.Round(x.Value), (int)Math.Round(y.Value),
            (int)Math.Round(z ?? 0), round, weapon?.Replace("weapon_", "", StringComparison.OrdinalIgnoreCase), text));
    }

    private static int? Pos(double? v) => v is null ? null : (int)Math.Round(v.Value);

    private static bool IsNonGun(string? weapon) => weapon is null || NonGunWeapons.Contains(weapon);

    internal static string WeaponLabel(string? weapon)
    {
        if (string.IsNullOrWhiteSpace(weapon))
        {
            return "—";
        }

        var key = weapon.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase)
            ? weapon
            : "weapon_" + weapon;
        return WeaponNames.TryGetValue(key, out var name)
            ? name
            : key.Replace("weapon_", "", StringComparison.OrdinalIgnoreCase).ToUpperInvariant();
    }

    /// <summary>Most common paint kit for the player's top weapon (usages table, else mode of kill events).</summary>
    internal static int? TopPaintKit(
        ulong steam,
        string? weaponKey,
        IGrouping<string, ParsedCombatJson>? topKills,
        IReadOnlyList<ParsedWeaponSkinUsageJson>? usages)
    {
        if (string.IsNullOrWhiteSpace(weaponKey))
        {
            return null;
        }

        var want = BestWeaponPerformer.Normalize(weaponKey);
        var fromUsage = usages?
            .Where(u => u.SteamId == steam
                        && u.PaintKit > 0
                        && string.Equals(BestWeaponPerformer.Normalize(u.Weapon), want, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(u => u.Kills)
            .ThenByDescending(u => u.Fires)
            .FirstOrDefault();
        if (fromUsage is not null)
        {
            return fromUsage.PaintKit;
        }

        return topKills?
            .Where(e => e.PaintKit is > 0)
            .GroupBy(e => e.PaintKit!.Value)
            .OrderByDescending(g => g.Count())
            .Select(g => (int?)g.Key)
            .FirstOrDefault();
    }

    /// <summary>Mode paint kit for <paramref name="steam"/> kills with <paramref name="weaponKey"/>.</summary>
    internal static int? PaintKitForWeapon(
        ParsedDemoMinimalJson? parsed,
        ulong? steam,
        string? weaponKey)
    {
        if (parsed is null || steam is null || string.IsNullOrWhiteSpace(weaponKey))
        {
            return null;
        }

        var want = BestWeaponPerformer.Normalize(weaponKey);
        var kills = (parsed.CombatEvents ?? new List<ParsedCombatJson>())
            .Where(e => e.EventType == "player_death"
                        && e.AttackerSteamId == steam
                        && e.VictimSteamId != steam
                        && e.PaintKit is > 0
                        && !string.IsNullOrWhiteSpace(e.Weapon)
                        && string.Equals(BestWeaponPerformer.Normalize(e.Weapon), want, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var grouped = kills
            .GroupBy(e => e.PaintKit!.Value)
            .OrderByDescending(g => g.Count())
            .FirstOrDefault();
        if (grouped is not null)
        {
            return grouped.Key;
        }

        return TopPaintKit(steam.Value, want, null, parsed.WeaponSkinUsages);
    }

    private static string HitGroupLabel(int? group) => group switch
    {
        1 => "głowa",
        2 => "klatka piersiowa",
        3 => "brzuch",
        4 => "lewa ręka",
        5 => "prawa ręka",
        6 => "lewa noga",
        7 => "prawa noga",
        8 => "szyja",
        _ => "ciało"
    };

    private static string? SideLabel(string? team) => team switch
    {
        "Terrorist" => "T",
        "CounterTerrorist" => "CT",
        _ => null
    };

    /// <summary>
    /// Ikona końca rundy jak na tablicy wyników CS2. Najpierw powód z dema (RoundEndReason),
    /// a dla starszych JSON-ów bez niego wniosek ze zdarzeń bomby i liczby zgonów strony przegranej.
    /// </summary>
    internal static string? RoundEndReason(
        ParsedRoundEndJson end,
        ParsedDemoMinimalJson p,
        IReadOnlyDictionary<int, string> teamByUser,
        Func<int, bool> inRound)
    {
        switch (end.Reason)
        {
            case 1: return "bomb";
            case 7: return "defuse";
            case 8 or 9 or 17 or 18: return "elimination";
            case 12: return "time";
        }

        if (string.IsNullOrWhiteSpace(end.Winner))
        {
            return null;
        }

        var objectives = (p.ObjectiveEvents ?? new List<ParsedObjectiveJson>()).Where(o => inRound(o.Tick)).ToList();
        if (end.Winner == "Terrorist" && objectives.Any(o => o.EventType == "bomb_exploded"))
        {
            return "bomb";
        }

        if (end.Winner == "CounterTerrorist" && objectives.Any(o => o.EventType == "bomb_defused"))
        {
            return "defuse";
        }

        if (end.Winner == "CounterTerrorist" && !objectives.Any(o => o.EventType == "bomb_planted"))
        {
            var loserSize = teamByUser.Values.Count(t => t == "Terrorist");
            var loserDeaths = (p.CombatEvents ?? new List<ParsedCombatJson>())
                .Where(e => e.EventType == "player_death" && inRound(e.Tick))
                .Select(e => e.VictimUserId)
                .Where(id => id is int u && teamByUser.TryGetValue(u, out var t) && t == "Terrorist")
                .Distinct()
                .Count();
            return loserSize > 0 && loserDeaths < loserSize ? "time" : "elimination";
        }

        return "elimination";
    }

    /// <summary>Ostatni niezerowy rating/ranga lokalnego gracza z migawek ekonomii (freeze time).</summary>
    public PlayerRankDto? GetLocalRank(string sessionId)
    {
        var bundle = _catalog.GetBundle(sessionId);
        var local = bundle?.Features.LocalPlayerSteamId;
        var snaps = bundle?.Parsed?.EconomySnapshots;
        if (local is null || snaps is null)
        {
            return null;
        }

        var entry = snaps
            .OrderByDescending(s => s.RoundIndex)
            .SelectMany(s => s.PlayerEconomy ?? new List<ParsedEconomyEntryJson>())
            .FirstOrDefault(e => e.SteamId == local && e.Rank > 0);
        return entry is null ? null : new PlayerRankDto(entry.Rank, entry.RankType, entry.CompetitiveWins);
    }

    private sealed record RoundModel(
        RoundSummaryDto Summary,
        IReadOnlyList<TimelineClusterDto> Clusters,
        IReadOnlyList<int> Ruler);

    private sealed record MatchModel(
        IReadOnlyList<RoundModel> Rounds,
        IReadOnlyList<HeatPointDto> Heat,
        IReadOnlyList<HeatPathDto> Paths,
        IReadOnlyList<HeatFlashDto> FlashMarkers,
        FlashEfficiencyReport? Flash);
}
