using System.Globalization;

namespace AimDNA.Ingest;

/// <summary>
/// Raport tygodniowy: trendy metryk tydzień do tygodnia, najlepszy i najgorszy mecz, zmiana archetypu
/// i postęp celów treningowych. Jeden algorytm dla panelu (strona /raport) i traya (krótkie podsumowanie + powiadomienie).
/// Tydzień zaczyna się w poniedziałek o 00:00 czasu lokalnego.
/// </summary>
public static class WeeklyReports
{
    /// <summary>Klucz metryki „overall” AimDNA (spoza <see cref="MetricIds"/>, bo nie jest celem treningowym).</summary>
    public const string Overall = "overall";

    /// <summary>Ile tygodni przed raportowanym tygodniem bierzemy do średniej odniesienia, gdy poprzedni tydzień był pusty.</summary>
    public const int BaselineWeeks = 4;

    /// <summary>Metryki pokazywane w trendach, w kolejności wyświetlania.</summary>
    public static IReadOnlyList<WeeklyMetricDef> Metrics { get; } = new WeeklyMetricDef[]
    {
        new(Overall, "Overall AimDNA", true, 1.0),
        new(MetricIds.Adr, "ADR", true, 2.0),
        new(MetricIds.KillDeathRatio, "K/D", true, 0.05),
        new(MetricIds.HeadshotKillShare, "HS % zabójstw", true, 0.01),
        new(MetricIds.Accuracy, "Celność", true, 0.01),
        new(MetricIds.KastRate, "KAST", true, 0.01),
        new(MetricIds.MedianReactionTimeMs, "Czas reakcji (mediana)", false, 10),
        new(MetricIds.CounterStrafeGoodRatio, "Counter-strafe", true, 0.01),
        new(MetricIds.CrosshairWithin5Share, "Celownik ≤ 5°", true, 0.01),
        new(MetricIds.OpeningSuccessRate, "Wygrane otwarcia", true, 0.02),
        new(MetricIds.UtilityGrenadesPerRound, "Granaty / rundę", true, 0.05),
        new(MetricIds.ScopedMedianRmsDeg, "Drżenie w lunecie", false, 0.003),
        new(MetricIds.StressToCalmRatio, "Drżenie pod presją", false, 0.05),
    };

    /// <summary>Poniedziałek 00:00 czasu lokalnego tygodnia, w którym leży <paramref name="instant"/>.</summary>
    public static DateTimeOffset WeekStart(DateTimeOffset instant, TimeZoneInfo? tz = null)
    {
        tz ??= TimeZoneInfo.Local;
        var local = TimeZoneInfo.ConvertTime(instant, tz);
        var monday = local.Date.AddDays(-(((int)local.DayOfWeek + 6) % 7));
        return new DateTimeOffset(monday, tz.GetUtcOffset(monday));
    }

    /// <summary>Kolejny poniedziałek 00:00 (z poprawnym przesunięciem przy zmianie czasu).</summary>
    public static DateTimeOffset NextWeekStart(DateTimeOffset weekStart, TimeZoneInfo? tz = null)
    {
        tz ??= TimeZoneInfo.Local;
        var next = TimeZoneInfo.ConvertTime(weekStart, tz).Date.AddDays(7);
        return new DateTimeOffset(next, tz.GetUtcOffset(next));
    }

    public static DateTimeOffset PreviousWeekStart(DateTimeOffset weekStart, TimeZoneInfo? tz = null)
    {
        tz ??= TimeZoneInfo.Local;
        var prev = TimeZoneInfo.ConvertTime(weekStart, tz).Date.AddDays(-7);
        return new DateTimeOffset(prev, tz.GetUtcOffset(prev));
    }

    /// <summary>Tygodnie, w których jest co najmniej jeden mecz, od najnowszego.</summary>
    public static IReadOnlyList<DateTimeOffset> WeeksWithMatches(IEnumerable<WeeklyMatch> matches, TimeZoneInfo? tz = null) =>
        matches.Select(m => WeekStart(m.PlayedUtc, tz)).Distinct().OrderByDescending(w => w).ToList();

    public static WeeklyReport Build(IEnumerable<WeeklyMatch> matches, DateTimeOffset weekStart, TimeZoneInfo? tz = null)
    {
        tz ??= TimeZoneInfo.Local;
        weekStart = WeekStart(weekStart, tz);
        var weekEnd = NextWeekStart(weekStart, tz);
        var prevStart = PreviousWeekStart(weekStart, tz);
        var baselineStart = weekStart;
        for (var i = 0; i < BaselineWeeks; i++)
        {
            baselineStart = PreviousWeekStart(baselineStart, tz);
        }

        var all = matches.OrderBy(m => m.PlayedUtc).ThenBy(m => m.SessionId, StringComparer.Ordinal).ToList();
        var week = all.Where(m => m.PlayedUtc >= weekStart && m.PlayedUtc < weekEnd).ToList();
        var prev = all.Where(m => m.PlayedUtc >= prevStart && m.PlayedUtc < weekStart).ToList();
        var baseline = all.Where(m => m.PlayedUtc >= baselineStart && m.PlayedUtc < weekStart).ToList();

        var trends = Metrics.Select(d => Trend(d, week, prev, baseline)).ToList();
        var (best, worst, rankedBy) = BestAndWorst(week);
        var archetype = Archetype(week, all.Where(m => m.PlayedUtc < weekStart).ToList());
        var goals = Goals(all, weekStart, weekEnd);
        var weeks = RecentWeeks(all, weekStart, tz, 8);

        var report = new WeeklyReport(
            weekStart,
            weekEnd,
            ISOWeek.GetWeekOfYear(TimeZoneInfo.ConvertTime(weekStart, tz).DateTime),
            week,
            prev.Count,
            week.Count(m => m.Result == "win"),
            week.Count(m => m.Result == "loss"),
            week.Count(m => m.Result == "draw"),
            trends,
            best,
            worst,
            rankedBy,
            archetype,
            goals,
            weeks,
            Array.Empty<string>());
        return report with { Headlines = Headlines(report) };
    }

    private static WeeklyMetricTrend Trend(WeeklyMetricDef def, List<WeeklyMatch> week, List<WeeklyMatch> prev, List<WeeklyMatch> baseline)
    {
        var series = week.Select(m => m.Value(def.Id)).Where(v => v is not null).Select(v => v!.Value).ToList();
        var prevValues = prev.Select(m => m.Value(def.Id)).OfType<double>().ToList();
        var baseValues = baseline.Select(m => m.Value(def.Id)).OfType<double>().ToList();

        double? thisAvg = series.Count > 0 ? series.Average() : null;
        double? reference;
        string comparedTo;
        int referenceMatches;
        if (prevValues.Count > 0)
        {
            reference = prevValues.Average();
            comparedTo = "poprzedni tydzień";
            referenceMatches = prevValues.Count;
        }
        else if (baseValues.Count > 0)
        {
            reference = baseValues.Average();
            comparedTo = $"średnia z {BaselineWeeks} tygodni";
            referenceMatches = baseValues.Count;
        }
        else
        {
            reference = null;
            comparedTo = "brak wcześniejszych meczów";
            referenceMatches = 0;
        }

        double? delta = thisAvg is { } a && reference is { } r ? a - r : null;
        var direction = delta switch
        {
            null => TrendDirection.NoData,
            { } d when Math.Abs(d) < def.MinChange => TrendDirection.Stable,
            { } d => (d > 0) == def.HigherIsBetter ? TrendDirection.Better : TrendDirection.Worse,
        };

        return new WeeklyMetricTrend(def, thisAvg, series.Count, reference, referenceMatches, comparedTo, delta, direction, series);
    }

    private static (WeeklyMatchHighlight? Best, WeeklyMatchHighlight? Worst, string RankedBy) BestAndWorst(List<WeeklyMatch> week)
    {
        if (week.Count == 0)
        {
            return (null, null, "");
        }

        string key;
        string rankedBy;
        if (week.Count(m => m.Overall is not null) >= Math.Max(1, week.Count / 2))
        {
            key = Overall;
            rankedBy = "overall AimDNA";
        }
        else if (week.Any(m => m.Value(MetricIds.Adr) is not null))
        {
            key = MetricIds.Adr;
            rankedBy = "ADR";
        }
        else
        {
            key = MetricIds.KillDeathRatio;
            rankedBy = "K/D";
        }

        var ranked = week
            .Where(m => m.Value(key) is not null)
            .OrderByDescending(m => m.Value(key))
            .ThenByDescending(m => m.PlayedUtc)
            .ToList();
        if (ranked.Count == 0)
        {
            return (null, null, "");
        }

        var best = Highlight(ranked[0], week, true);
        var worst = ranked.Count >= 2 ? Highlight(ranked[^1], week, false) : null;
        return (best, worst, rankedBy);
    }

    /// <summary>Mecz + 2 metryki, w których najbardziej odstaje od średniej tygodnia (w dobrą stronę dla najlepszego, w złą dla najgorszego).</summary>
    private static WeeklyMatchHighlight Highlight(WeeklyMatch match, List<WeeklyMatch> week, bool best)
    {
        var notes = new List<(double Score, string Text)>();
        foreach (var def in Metrics)
        {
            if (match.Value(def.Id) is not { } v)
            {
                continue;
            }

            var others = week.Where(m => !ReferenceEquals(m, match)).Select(m => m.Value(def.Id)).OfType<double>().ToList();
            if (others.Count == 0)
            {
                continue;
            }

            var avg = others.Average();
            var scale = Math.Max(Math.Abs(avg), def.MinChange * 5);
            var rel = (v - avg) / scale * (def.HigherIsBetter ? 1 : -1);
            if (best ? rel > 0.05 : rel < -0.05)
            {
                notes.Add((Math.Abs(rel), $"{def.Label} {FormatValue(def.Id, v)} (reszta tygodnia {FormatValue(def.Id, avg)})"));
            }
        }

        return new WeeklyMatchHighlight(match, notes.OrderByDescending(n => n.Score).Take(2).Select(n => n.Text).ToList());
    }

    private static WeeklyArchetype Archetype(List<WeeklyMatch> week, List<WeeklyMatch> before)
    {
        var counts = week
            .Where(m => !string.IsNullOrWhiteSpace(m.Archetype))
            .GroupBy(m => m.Archetype!.Trim())
            .Select(g => new ArchetypeCount(g.Key, g.Count(), g.Max(m => m.PlayedUtc)))
            .OrderByDescending(c => c.Matches)
            .ThenByDescending(c => c.LastPlayedUtc)
            .ToList();

        // Odniesienie: dominujący archetyp ostatnich 5 meczów przed tygodniem.
        var previous = before
            .Where(m => !string.IsNullOrWhiteSpace(m.Archetype))
            .TakeLast(5)
            .GroupBy(m => m.Archetype!.Trim())
            .OrderByDescending(g => g.Count())
            .ThenByDescending(g => g.Max(m => m.PlayedUtc))
            .Select(g => g.Key)
            .FirstOrDefault();

        var current = counts.FirstOrDefault()?.Name;
        var changed = current is not null && previous is not null && !string.Equals(current, previous, StringComparison.OrdinalIgnoreCase);
        return new WeeklyArchetype(current, previous, changed, counts);
    }

    private static IReadOnlyList<WeeklyGoalChange> Goals(List<WeeklyMatch> all, DateTimeOffset weekStart, DateTimeOffset weekEnd)
    {
        var before = all.Where(m => m.PlayedUtc < weekStart).Select(m => m.Snapshot).ToList();
        var after = all.Where(m => m.PlayedUtc < weekEnd).Select(m => m.Snapshot).ToList();
        var week = all.Where(m => m.PlayedUtc >= weekStart && m.PlayedUtc < weekEnd).ToList();

        var list = new List<WeeklyGoalChange>();
        foreach (var goal in TrainingGoals.Catalog)
        {
            var values = week.Select(m => m.Value(goal.MetricId)).OfType<double>().ToList();
            if (values.Count == 0)
            {
                continue;
            }

            var b = TrainingGoals.Evaluate(goal, before);
            var a = TrainingGoals.Evaluate(goal, after);
            var change = (b.Status, a.Status) switch
            {
                (not GoalStatus.Achieved, GoalStatus.Achieved) => GoalChange.NewlyAchieved,
                (GoalStatus.Achieved, not GoalStatus.Achieved) => GoalChange.Lost,
                (GoalStatus.Achieved, GoalStatus.Achieved) => GoalChange.KeptAchieved,
                _ when a.MatchesMet > b.MatchesMet => GoalChange.Closer,
                _ when a.MatchesMet < b.MatchesMet => GoalChange.Further,
                _ => GoalChange.Same,
            };
            list.Add(new WeeklyGoalChange(goal, b, a, values.Count, values.Count(goal.IsMet), change));
        }

        return list.OrderBy(g => g.Change).ThenBy(g => g.After.MatchesToGo ?? int.MaxValue).ToList();
    }

    private static IReadOnlyList<WeekPoint> RecentWeeks(List<WeeklyMatch> all, DateTimeOffset weekStart, TimeZoneInfo tz, int count)
    {
        var starts = new List<DateTimeOffset> { weekStart };
        for (var i = 1; i < count; i++)
        {
            starts.Insert(0, PreviousWeekStart(starts[0], tz));
        }

        return starts.Select(s =>
        {
            var e = NextWeekStart(s, tz);
            var ms = all.Where(m => m.PlayedUtc >= s && m.PlayedUtc < e).ToList();
            var overall = ms.Select(m => m.Overall).OfType<double>().ToList();
            return new WeekPoint(s, ms.Count, ms.Count(m => m.Result == "win"), overall.Count > 0 ? overall.Average() : null);
        }).ToList();
    }

    private static IReadOnlyList<string> Headlines(WeeklyReport r)
    {
        var list = new List<string>();
        if (r.Matches.Count == 0)
        {
            list.Add("W tym tygodniu nie było meczów.");
            return list;
        }

        var ranked = r.Trends
            .Where(t => t.Delta is not null && t.Direction is TrendDirection.Better or TrendDirection.Worse)
            .Select(t => (Trend: t, Score: Math.Abs(t.Delta!.Value) / Math.Max(Math.Abs(t.Reference ?? 0), t.Definition.MinChange * 5)))
            .OrderByDescending(x => x.Score)
            .ToList();

        if (ranked.FirstOrDefault(x => x.Trend.Direction == TrendDirection.Better).Trend is { } up)
        {
            list.Add($"Największa poprawa: {LowerFirst(up.Definition.Label)} {FormatValue(up.Definition.Id, up.Reference!.Value)} → {FormatValue(up.Definition.Id, up.ThisWeek!.Value)}.");
        }

        if (ranked.FirstOrDefault(x => x.Trend.Direction == TrendDirection.Worse).Trend is { } down)
        {
            list.Add($"Do poprawy: {LowerFirst(down.Definition.Label)} {FormatValue(down.Definition.Id, down.Reference!.Value)} → {FormatValue(down.Definition.Id, down.ThisWeek!.Value)}.");
        }

        if (r.Archetype.Changed)
        {
            list.Add($"Zmiana archetypu: {r.Archetype.Previous} → {r.Archetype.Current}.");
        }

        foreach (var g in r.Goals.Where(g => g.Change == GoalChange.NewlyAchieved))
        {
            list.Add($"Cel osiągnięty: {g.Goal.Title}.");
        }

        foreach (var g in r.Goals.Where(g => g.Change == GoalChange.Lost))
        {
            list.Add($"Cel wypadł z zaliczenia: {g.Goal.Title}.");
        }

        return list;
    }

    /// <summary>„Celność” → „celność”, ale skróty („ADR”, „HS %”, „K/D”) zostają bez zmian.</summary>
    private static string LowerFirst(string label) =>
        label.Length > 1 && char.IsUpper(label[0]) && !char.IsUpper(label[1]) && label[1] != '/'
            ? char.ToLowerInvariant(label[0]) + label[1..]
            : label;

    /// <summary>Krótki tekst do dymka w trayu (Windows ucina tekst powiadomienia ok. 255 znaków).</summary>
    public static string ShortSummary(WeeklyReport r, int maxLength = 250)
    {
        if (r.Matches.Count == 0)
        {
            return "Brak meczów w tym tygodniu.";
        }

        var parts = new List<string>
        {
            $"{r.Matches.Count} {MatchesWord(r.Matches.Count)} ({r.Wins}W/{r.Losses}P{(r.Draws > 0 ? $"/{r.Draws}R" : "")})."
        };
        var overall = r.Trends.FirstOrDefault(t => t.Definition.Id == Overall);
        if (overall?.ThisWeek is { } o)
        {
            parts.Add(overall.Reference is { } p
                ? $"Overall {p:0} → {o:0} {Arrow(overall.Direction)}."
                : $"Overall {o:0}.");
        }

        parts.AddRange(r.Headlines.Where(h =>
            !h.StartsWith("Cel osiągnięty", StringComparison.Ordinal) &&
            (!h.StartsWith("Największa", StringComparison.Ordinal) || overall?.ThisWeek is null)));
        var achieved = r.Goals.Where(g => g.Change == GoalChange.NewlyAchieved).ToList();
        if (achieved.Count == 1)
        {
            parts.Add($"Cel osiągnięty: {achieved[0].Goal.Title}.");
        }
        else if (achieved.Count > 1)
        {
            parts.Add($"Osiągnięte cele: {achieved.Count}.");
        }
        if (r.Best is { } best)
        {
            parts.Add($"Najlepszy: {best.Match.MapName} {best.Match.ScoreText}.");
        }

        var text = "";
        foreach (var p in parts)
        {
            var next = text.Length == 0 ? p : text + " " + p;
            if (next.Length > maxLength)
            {
                break;
            }

            text = next;
        }

        return text;
    }

    public static string Arrow(TrendDirection d) => d switch
    {
        TrendDirection.Better => "▲",
        TrendDirection.Worse => "▼",
        TrendDirection.Stable => "=",
        _ => "",
    };

    public static string MatchesWord(int n) =>
        n == 1 ? "mecz" : (n % 10 is >= 2 and <= 4 && n % 100 is < 12 or > 14) ? "mecze" : "meczów";

    public static string FormatValue(string metricId, double value) => metricId switch
    {
        Overall => value.ToString("0", CultureInfo.InvariantCulture),
        MetricIds.UtilityGrenadesPerRound => value.ToString("0.00", CultureInfo.InvariantCulture),
        _ => MetricFormat.Format(metricId, value),
    };

    /// <summary>Zmiana wartości ze znakiem, dla udziałów w punktach procentowych.</summary>
    public static string FormatDelta(string metricId, double delta)
    {
        var sign = delta >= 0 ? "+" : "−";
        var abs = Math.Abs(delta);
        if (MetricFormat.IsShare(metricId))
        {
            return sign + (abs * 100).ToString("0.#", CultureInfo.InvariantCulture) + " pp";
        }

        return sign + FormatValue(metricId, abs);
    }
}

/// <summary>Jeden mecz właściciela w raporcie tygodniowym.</summary>
public sealed record WeeklyMatch(
    string SessionId,
    DateTimeOffset PlayedUtc,
    string? MapName,
    string? Result,
    int? ScoreLocal,
    int? ScoreEnemy,
    double? Overall,
    string? Archetype,
    MatchMetricSnapshot Snapshot)
{
    public double? Value(string metricId)
    {
        if (metricId == WeeklyReports.Overall)
        {
            return Overall is { } o && double.IsFinite(o) ? o : null;
        }

        return Snapshot.Values.TryGetValue(metricId, out var v) && double.IsFinite(v) ? v : null;
    }

    public string ScoreText => ScoreLocal is { } l && ScoreEnemy is { } e ? $"{l}:{e}" : "";
}

public sealed record WeeklyMetricDef(string Id, string Label, bool HigherIsBetter, double MinChange);

public enum TrendDirection
{
    NoData,
    Stable,
    Better,
    Worse,
}

public sealed record WeeklyMetricTrend(
    WeeklyMetricDef Definition,
    double? ThisWeek,
    int ThisWeekMatches,
    double? Reference,
    int ReferenceMatches,
    string ComparedTo,
    double? Delta,
    TrendDirection Direction,
    IReadOnlyList<double> Series);

public sealed record WeeklyMatchHighlight(WeeklyMatch Match, IReadOnlyList<string> Notes);

public sealed record ArchetypeCount(string Name, int Matches, DateTimeOffset LastPlayedUtc);

public sealed record WeeklyArchetype(string? Current, string? Previous, bool Changed, IReadOnlyList<ArchetypeCount> Counts);

/// <summary>Kolejność wartości = kolejność wyświetlania (najciekawsze pierwsze).</summary>
public enum GoalChange
{
    NewlyAchieved,
    Closer,
    Lost,
    Further,
    KeptAchieved,
    Same,
}

public sealed record WeeklyGoalChange(
    TrainingGoalDefinition Goal,
    TrainingGoalProgress Before,
    TrainingGoalProgress After,
    int MatchesThisWeek,
    int MetThisWeek,
    GoalChange Change);

public sealed record WeekPoint(DateTimeOffset WeekStart, int Matches, int Wins, double? AverageOverall);

public sealed record WeeklyReport(
    DateTimeOffset WeekStart,
    DateTimeOffset WeekEnd,
    int IsoWeek,
    IReadOnlyList<WeeklyMatch> Matches,
    int PreviousWeekMatches,
    int Wins,
    int Losses,
    int Draws,
    IReadOnlyList<WeeklyMetricTrend> Trends,
    WeeklyMatchHighlight? Best,
    WeeklyMatchHighlight? Worst,
    string RankedBy,
    WeeklyArchetype Archetype,
    IReadOnlyList<WeeklyGoalChange> Goals,
    IReadOnlyList<WeekPoint> RecentWeeks,
    IReadOnlyList<string> Headlines);

/// <summary>
/// Źródło meczów dla traya: czyta bazę bez dokumentów cech (metryki z <c>metric_values</c>). Panel buduje pełniejsze
/// snapshoty z dokumentu cech, więc w trayu część metryk (np. counter-strafe, celownik) może być pusta.
/// </summary>
public static class WeeklyReportSource
{
    public static IReadOnlyList<WeeklyMatch> FromStore(MatchStore store, DateTimeOffset since)
    {
        var list = new List<WeeklyMatch>();
        foreach (var row in store.ListMatches())
        {
            if (!row.IsOwner || row.EndedUtc < since)
            {
                continue;
            }

            var metrics = store.GetMetrics(row.Id).ToDictionary(m => m.Metric, m => m.Value, StringComparer.Ordinal);
            list.Add(FromRow(row, metrics));
        }

        return list;
    }

    public static WeeklyMatch FromRow(MatchSummaryRow row, IReadOnlyDictionary<string, double> metrics)
    {
        var v = new Dictionary<string, double>(StringComparer.Ordinal);

        void Map(string from, string to, Func<double, double>? f = null)
        {
            if (metrics.TryGetValue(from, out var x) && double.IsFinite(x))
            {
                v[to] = f is null ? x : f(x);
            }
        }

        Map("combat.accuracy", MetricIds.Accuracy);
        Map("rt.median_ms", MetricIds.MedianReactionTimeMs);
        Map("jitter.stress_to_calm", MetricIds.StressToCalmRatio);
        Map("demo.adr", MetricIds.Adr);
        Map("demo.hs_percent", MetricIds.HeadshotKillShare, x => x > 1 ? x / 100.0 : x);
        if (metrics.TryGetValue("demo.kills", out var k) && metrics.TryGetValue("demo.deaths", out var d) && d > 0)
        {
            v[MetricIds.KillDeathRatio] = k / d;
        }

        var id = row.Id.ToString(CultureInfo.InvariantCulture);
        return new WeeklyMatch(id, row.EndedUtc, row.MapName, row.Result, row.ScoreLocal, row.ScoreEnemy, row.Overall, row.Archetype,
            new MatchMetricSnapshot(id, row.EndedUtc, v, row.MapName));
    }
}
