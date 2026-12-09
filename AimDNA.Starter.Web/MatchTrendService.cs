using System.Collections.Concurrent;
using System.Globalization;
using AimDNA.Ingest;

namespace AimDNA.Starter.Web;

/// <summary>Zmiana metryki względem średniej z poprzednich meczów (do strzałek trendu w panelu).</summary>
public sealed record MetricTrend(
    string Key,
    double Current,
    double PreviousAverage,
    int PreviousCount,
    bool HigherIsBetter)
{
    public double Delta => Current - PreviousAverage;

    /// <summary>Zmiana względna (0.05 = 5 %); null, gdy średnia jest zerowa.</summary>
    public double? Relative => Math.Abs(PreviousAverage) < 1e-9 ? null : Delta / Math.Abs(PreviousAverage);

    /// <summary>Zmiany poniżej 2 % (lub bardzo małe bezwzględnie) traktujemy jako „bez zmian”.</summary>
    public bool IsFlat => Relative is { } r ? Math.Abs(r) < 0.02 : Math.Abs(Delta) < 1e-6;

    public bool IsImprovement => !IsFlat && (Delta > 0) == HigherIsBetter;
}

/// <summary>Drobne dane do listy meczów, liczone leniwie w tle (najlepsza broń meczu).</summary>
internal sealed record MatchListExtras(string? WeaponKey, string? WeaponLabel, string? WeaponIcon, int WeaponKills)
{
    /// <summary>Zabójstwa i śmierci gracza w pikselach radaru (mini-heatmapa na kafelku meczu).</summary>
    public IReadOnlyList<MiniHeatPoint> Heat { get; init; } = Array.Empty<MiniHeatPoint>();
}

/// <summary>
/// Liczy strzałki trendu (bieżący mecz vs średnia z N poprzednich meczów właściciela) i dodatki do listy meczów.
/// Wartości metryk meczu są niezmienne, więc trzymamy je w pamięci po id + znaczniku aktualizacji meczu.
/// </summary>
internal sealed class MatchTrendService
{
    public const int DefaultWindow = 5;

    private readonly FeatureDashboardService _features;
    private readonly FeaturesCatalogService _catalog;
    private readonly CsIconCatalog _icons;
    private readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, double>> _values = new();
    private readonly ConcurrentDictionary<string, MatchListExtras> _extras = new();
    private readonly MapCatalogService? _maps;

    // Lista meczów renderuje się co 5 s i po każdym gotowym wierszu — bez tego każdy render odpalał od nowa
    // liczenie dla wszystkich niegotowych meczów naraz (N równoległych deserializacji dema = lagi panelu).
    private readonly ConcurrentDictionary<string, byte> _pending = new();
    private readonly SemaphoreSlim _extrasGate = new(2, 2);

    /// <summary>Metryka → czy wyższa wartość jest lepsza.</summary>
    public static readonly IReadOnlyDictionary<string, bool> Direction = new Dictionary<string, bool>
    {
        ["overall"] = true,
        ["rt"] = false,
        ["acc"] = true,
        ["tilt"] = false,
        ["rating"] = true,
        ["hs"] = true,
        ["scopedRt"] = false,
        ["scopedJitter"] = false,
        ["xhairDeg"] = false,
        ["xhair5"] = true,
        ["stress"] = false,
        ["csGood"] = true,
        ["csAccurate"] = true,
        ["csStrict"] = true,
        ["kast"] = true,
    };

    public MatchTrendService(FeatureDashboardService features, FeaturesCatalogService catalog, CsIconCatalog icons,
        MapCatalogService? maps = null)
    {
        _features = features;
        _catalog = catalog;
        _icons = icons;
        _maps = maps;
    }

    /// <summary>Trendy wszystkich metryk bieżącego meczu względem do <paramref name="window"/> wcześniejszych meczów.</summary>
    public IReadOnlyDictionary<string, MetricTrend> GetTrends(string sessionId, int window = DefaultWindow)
    {
        var sessions = _catalog.GetSummaries();
        var current = sessions.FirstOrDefault(s => s.Id == sessionId);
        if (current?.EndedUtc is not { } ended)
        {
            return new Dictionary<string, MetricTrend>();
        }

        var owners = OwnerIds();
        var previous = sessions
            .Where(s => s.Id != sessionId && s.EndedUtc is { } e && e < ended)
            .Where(s => owners is null || owners.Contains(s.Id))
            .OrderByDescending(s => s.EndedUtc)
            .Take(Math.Max(1, window))
            .ToList();
        if (previous.Count == 0)
        {
            return new Dictionary<string, MetricTrend>();
        }

        var now = ValuesFor(sessionId);
        var past = previous.Select(p => ValuesFor(p.Id)).ToList();
        var result = new Dictionary<string, MetricTrend>(StringComparer.Ordinal);
        foreach (var (key, value) in now)
        {
            var samples = past.Where(p => p.ContainsKey(key)).Select(p => p[key]).ToList();
            if (samples.Count == 0)
            {
                continue;
            }

            result[key] = new MetricTrend(key, value, samples.Average(), samples.Count, Direction.GetValueOrDefault(key, true));
        }

        return result;
    }

    /// <summary>Wartości metryk jednego meczu (te same jednostki co na dashboardzie: udziały 0–1, ms, stopnie).</summary>
    public IReadOnlyDictionary<string, double> ValuesFor(string sessionId)
    {
        var stamp = Stamp(sessionId);
        var key = sessionId + "|" + stamp;
        return _values.GetOrAdd(key, _ => Compute(sessionId));
    }

    /// <summary>Gotowe dodatki do wiersza listy meczów albo null, jeśli jeszcze się liczą (wtedy startuje liczenie w tle).</summary>
    public MatchListExtras? TryGetExtras(string sessionId, Action? onReady = null)
    {
        var key = sessionId + "|" + Stamp(sessionId);
        if (_extras.TryGetValue(key, out var ready))
        {
            return ready;
        }

        if (!_pending.TryAdd(key, 0))
        {
            return null; // już się liczy — nie dokładamy drugiego zadania
        }

        _ = Task.Run(async () =>
        {
            await _extrasGate.WaitAsync();
            MatchListExtras extras;
            try
            {
                var best = _features.GetBestPerformer(sessionId);
                extras = best is null
                    ? new MatchListExtras(null, null, null, 0)
                    : new MatchListExtras(best.WeaponKey, best.WeaponLabel, _icons.Weapon(best.WeaponKey), best.Kills);
                extras = extras with { Heat = MiniHeatFor(sessionId) };
            }
            catch
            {
                extras = new MatchListExtras(null, null, null, 0);
            }
            finally
            {
                _extrasGate.Release();
            }

            _extras[key] = extras;
            _pending.TryRemove(key, out _);
            onReady?.Invoke();
        });
        return null;
    }

    private IReadOnlyList<MiniHeatPoint> MiniHeatFor(string sessionId)
    {
        var bundle = _catalog.GetBundle(sessionId);
        if (_maps is null || bundle?.Parsed is null || bundle.Features.LocalPlayerSteamId is not { } local
            || _maps.Get(bundle.Parsed.MapName ?? bundle.Features.MapName) is not { } map)
        {
            return Array.Empty<MiniHeatPoint>();
        }

        return MatchMomentsService.MiniHeat(bundle.Parsed, local, map);
    }

    private HashSet<string>? OwnerIds()
    {
        var rows = _catalog.DbRows();
        return rows.Count == 0
            ? null
            : rows.Where(r => r.IsOwner).Select(r => r.Id.ToString(CultureInfo.InvariantCulture)).ToHashSet(StringComparer.Ordinal);
    }

    private string Stamp(string sessionId) =>
        _catalog.DbRows().FirstOrDefault(r => r.Id.ToString(CultureInfo.InvariantCulture) == sessionId)?.UpdatedUtc ?? "";

    private IReadOnlyDictionary<string, double> Compute(string sessionId)
    {
        var values = new Dictionary<string, double>(StringComparer.Ordinal);

        void Put(string key, double? v)
        {
            if (v is { } x && double.IsFinite(x))
            {
                values[key] = x;
            }
        }

        try
        {
            var radar = _features.GetProfileRadar(sessionId);
            if (radar is not null)
            {
                Put("overall", radar.Overall);
                Put("tilt", radar.TiltMeter);
            }

            var c = _features.GetCombatSummary(sessionId);
            if (c is not null)
            {
                Put("rt", c.MedianReactionTimeMs);
                Put("acc", c.Accuracy);
                Put("hs", c.HeadshotHitShare);
                Put("scopedRt", c.ScopedMedianReactionTimeMs);
                Put("scopedJitter", c.ScopedJitterRmsDeg);
                Put("xhairDeg", c.CrosshairMedianDeg);
                Put("xhair5", c.CrosshairWithin5Share);
                Put("stress", c.StressToCalmRatio);
                Put("csGood", c.CounterStrafeLeetifyRatio);
                Put("csAccurate", c.CounterStrafeAccurateRatio);
                Put("csStrict", c.CounterStrafeRate);
            }

            var hltv = _features.GetHltvRating(sessionId);
            if (hltv is not null)
            {
                Put("rating", hltv.Rating20);
                Put("kast", hltv.KastPercent / 100d);
            }
        }
        catch
        {
            // Uszkodzony mecz nie może wywrócić dashboardu; po prostu brak trendu.
        }

        return values;
    }
}
