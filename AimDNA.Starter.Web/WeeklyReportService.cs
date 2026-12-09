using System.Globalization;
using AimDNA.Ingest;

namespace AimDNA.Starter.Web;

/// <summary>
/// Strona „Raport tygodniowy”. Zbiera mecze właściciela z bazy (albo z folderu cech), buduje pełne
/// snapshoty metryk tak jak strona „Cele” i oddaje <see cref="WeeklyReport"/> policzony w Ingest.Core — tym samym
/// algorytmem, którego używa tray do powiadomienia.
/// </summary>
internal sealed class WeeklyReportService
{
    private readonly FeaturesCatalogService _catalog;
    private readonly MapCatalogService _maps;

    public WeeklyReportService(FeaturesCatalogService catalog, MapCatalogService maps)
    {
        _catalog = catalog;
        _maps = maps;
    }

    public IReadOnlyList<WeeklyMatch> GetMatches()
    {
        // W trybie bazy pomijamy mecze innych graczy (subject = other); w trybie folderu wszystkie są „moje”.
        var owners = _catalog.UsesDatabase
            ? _catalog.DbRows().Where(r => r.IsOwner).Select(r => r.Id.ToString(CultureInfo.InvariantCulture)).ToHashSet(StringComparer.Ordinal)
            : null;

        var list = new List<WeeklyMatch>();
        foreach (var s in _catalog.GetSummaries())
        {
            if (owners is not null && !owners.Contains(s.Id))
            {
                continue;
            }

            if (s.EndedUtc is not { } played || _catalog.GetBundle(s.Id) is not { } bundle)
            {
                continue;
            }

            var snapshot = TrainingGoalsService.BuildSnapshot(s.Id, played, bundle);
            list.Add(new WeeklyMatch(
                s.Id,
                played,
                // Nazwa z katalogu map (jak na dashboardzie), także w nagłówkach liczonych w Ingest.Core.
                _maps.DisplayName(s.MapName ?? bundle.Features.MapName),
                s.Result,
                s.ScoreLocal,
                s.ScoreEnemy,
                s.Overall ?? bundle.Features.Profile?.Overall,
                s.Archetype ?? bundle.Features.Profile?.Archetype,
                snapshot));
        }

        return list;
    }

    /// <param name="week">Dowolny dzień tygodnia; null = bieżący tydzień, a gdy jest pusty — ostatni tydzień z meczami.</param>
    public WeeklyReportViewModel Build(DateOnly? week = null)
    {
        var matches = GetMatches();
        var weeks = WeeklyReports.WeeksWithMatches(matches);
        var now = DateTimeOffset.Now;

        DateTimeOffset start;
        if (week is { } d)
        {
            var local = d.ToDateTime(TimeOnly.MinValue);
            start = WeeklyReports.WeekStart(new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)));
        }
        else
        {
            start = WeeklyReports.WeekStart(now);
            if (weeks.Count > 0 && !weeks.Contains(start))
            {
                start = weeks[0];
            }
        }

        var report = WeeklyReports.Build(matches, start);
        var older = weeks.Where(w => w < start).Cast<DateTimeOffset?>().FirstOrDefault();
        var newer = weeks.Where(w => w > start).Cast<DateTimeOffset?>().LastOrDefault();
        return new WeeklyReportViewModel(report, matches.Count, older, newer, start == WeeklyReports.WeekStart(now));
    }

    public static string WeekParam(DateTimeOffset weekStart) => weekStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <param name="Older">Najbliższy wcześniejszy tydzień z meczami (do nawigacji).</param>
/// <param name="Newer">Najbliższy późniejszy tydzień z meczami.</param>
internal sealed record WeeklyReportViewModel(
    WeeklyReport Report,
    int TotalMatches,
    DateTimeOffset? Older,
    DateTimeOffset? Newer,
    bool IsCurrentWeek);
