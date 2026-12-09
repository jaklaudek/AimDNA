namespace AimDNA.Ingest;

/// <summary>
/// Cele treningowe: mierzalne progi typu „counter-strafe ≥ 60 % w 4 z 5 ostatnich meczów”,
/// powiązane z regułami <see cref="TrainingRecommendations"/>. Postęp liczony jest z historii meczów gracza
/// (<see cref="MatchMetricSnapshot"/>), więc cel nie wymaga osobnego zapisu w bazie — wystarczą zapisane cechy meczów.
/// </summary>
public static class TrainingGoals
{
    /// <summary>Domyślne okno: ostatnie N meczów, w których metryka była dostępna.</summary>
    public const int DefaultWindow = 5;

    /// <summary>Ile meczów z okna musi spełnić próg, by cel uznać za osiągnięty.</summary>
    public const int DefaultRequired = 4;

    /// <summary>Katalog celów. Każdy cel wskazuje id reguł z <see cref="TrainingRecommendations"/>, które go uruchamiają.</summary>
    public static IReadOnlyList<TrainingGoalDefinition> Catalog { get; } = new List<TrainingGoalDefinition>
    {
        new("goal-counter-strafe", MetricIds.CounterStrafeGoodRatio, "Counter-strafe przed strzałem",
            GoalComparison.AtLeast, 0.60, DefaultWindow, DefaultRequired,
            new[] { "counter-strafe", "low-accuracy" },
            new[]
            {
                new TrainingDrill("Stop-shoot A/D na pustej mapie", 10, "Strafe A/D, puść klawisz i natychmiast wciśnij przeciwny, strzał dopiero po zatrzymaniu. Tempo powoli → szybko.", WorkshopMaps.MovementHub),
                new TrainingDrill("DM tylko z pierwszym strzałem po counter-strafe", 10, "Deathmatch rifle: żadnego strzelania w biegu; po każdym kontakcie świadomy stop.", WorkshopMaps.AimBotz),
            },
            "Demo nie daje czasu reakcji klawisza w ms, dlatego cel mierzy odsetek dobrych strzałów po ruchu (styl Leetify)."),

        new("goal-reaction-time", MetricIds.MedianReactionTimeMs, "Szybsza reakcja na spot",
            GoalComparison.AtMost, 350, DefaultWindow, DefaultRequired,
            new[] { "slow-rt", "scoped-jitter-rt", "psycho-low" },
            new[]
            {
                new TrainingDrill("DM first-shot", 10, "Po zobaczeniu modelu pierwszy strzał w głowę, bez sprayu; licz tylko pierwsze trafienia.", WorkshopMaps.AimBotz),
                new TrainingDrill("Reflex / flick na aim mapie", 5, "Krótkie bloki 60 s, przerwa 30 s, bez grania zmęczonym.", WorkshopMaps.FastAimReflex),
            }),

        new("goal-crosshair-placement", MetricIds.CrosshairWithin5Share, "Celownik na wysokości głowy",
            GoalComparison.AtLeast, 0.50, DefaultWindow, DefaultRequired,
            new[] { "crosshair-placement" },
            new[]
            {
                new TrainingDrill("Pre-aim common angles", 10, "Mapa meczu w trybie prac/workshop prefire, przechodzenie kątów z celownikiem na head level.", WorkshopMaps.YpracHub),
                new TrainingDrill("Chodzenie po mapie bez strzelania", 5, "Celownik przyklejony do krawędzi ścian na wysokości głowy, bez patrzenia w podłogę.", WorkshopMaps.MiragePrefire),
            }),

        new("goal-accuracy", MetricIds.Accuracy, "Wyższa celność",
            GoalComparison.AtLeast, 0.22, DefaultWindow, DefaultRequired,
            new[] { "low-accuracy", "combat-low" },
            new[]
            {
                new TrainingDrill("Kontrola sprayu AK/M4", 10, "Spray na ścianę, potem transfer sprayu między dwoma botami.", WorkshopMaps.RecoilMaster),
                new TrainingDrill("Tap/burst na dystansie", 5, "Na dalekich kątach tylko tapy i 2–3 strzałowe serie.", WorkshopMaps.AimBotz),
            }),

        new("goal-kast", MetricIds.KastRate, "Wkład w każdą rundę (KAST)",
            GoalComparison.AtLeast, 0.70, DefaultWindow, DefaultRequired,
            new[] { "low-kast", "kast-adr-mismatch", "kast-habit", "low-survive" },
            new[]
            {
                new TrainingDrill("Gra pod trade", 0, "W meczu: trzymaj dystans do kolegi, który peekuje, by móc odpowiedzieć w ~5 s."),
                new TrainingDrill("Przegląd 3 rund bez wkładu", 10, "Po meczu: dlaczego w tej rundzie nie było K/A/S/T? Jedna poprawka na następny mecz."),
            }),

        new("goal-adr", MetricIds.Adr, "Więcej obrażeń na rundę",
            GoalComparison.AtLeast, 75, DefaultWindow, DefaultRequired,
            new[] { "combat-low" },
            new[]
            {
                new TrainingDrill("DM rifle", 15, "Fokus na pierwszą kulę i dobijanie przeciwników zamiast zmiany celu.", WorkshopMaps.AimBotz),
            }),

        new("goal-opening", MetricIds.OpeningSuccessRate, "Wygrane pierwsze pojedynki",
            GoalComparison.AtLeast, 0.50, DefaultWindow, 3,
            new[] { "opening-deaths", "opening-rate-fail" },
            new[]
            {
                new TrainingDrill("Peek z flashem", 10, "Wyucz 2 pop-flashe na mapę meczu i peekuj tylko za flashem albo z tradem.", WorkshopMaps.YpracHub),
            }),

        new("goal-utility", MetricIds.UtilityGrenadesPerRound, "Więcej granatów w rundzie",
            GoalComparison.AtLeast, 0.9, DefaultWindow, DefaultRequired,
            new[] { "low-util" },
            new[]
            {
                new TrainingDrill("Lineupy na mapę meczu", 10, "2–3 smoke i 2 flashe na każdą stronę; powtórz każdy 5 razy.", WorkshopMaps.YpracHub),
            }),

        new("goal-scoped-jitter", MetricIds.ScopedMedianRmsDeg, "Spokojniejsza luneta",
            GoalComparison.AtMost, 0.07, DefaultWindow, DefaultRequired,
            new[] { "scoped-jitter", "scoped-jitter-rt" },
            new[]
            {
                new TrainingDrill("Scoped-still AWP", 10, "Trzymaj kąt w zoomie 10–15 s bez ruchu, potem pojedynczy flick.", WorkshopMaps.AimBotz),
            }),

        new("goal-tilt", MetricIds.StressToCalmRatio, "Mniej drżenia pod presją",
            GoalComparison.AtMost, 1.4, DefaultWindow, 3,
            new[] { "tilt-stress", "calm-jitter" },
            new[]
            {
                new TrainingDrill("Reset po śmierci", 0, "Po deathcie: 2 spokojne oddechy, info dla drużyny, bez force-peeka w następnej rundzie."),
            }),
    }.AsReadOnly();

    public static TrainingGoalDefinition? Find(string goalId) =>
        Catalog.FirstOrDefault(g => string.Equals(g.Id, goalId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Cele uruchomione przez rekomendacje (kolejność jak w rekomendacjach, bez duplikatów).</summary>
    public static IReadOnlyList<TrainingGoalDefinition> ForInsights(IEnumerable<TrainingInsight> insights)
    {
        var result = new List<TrainingGoalDefinition>();
        foreach (var insight in insights)
        {
            foreach (var goal in Catalog)
            {
                if (goal.TriggeredBy.Contains(insight.Id, StringComparer.OrdinalIgnoreCase) && !result.Contains(goal))
                {
                    result.Add(goal);
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Ocenia postęp celu. <paramref name="history"/> może być w dowolnej kolejności — sortujemy po dacie meczu
    /// (mecze bez daty traktowane jako najstarsze) i bierzemy ostatnie <see cref="TrainingGoalDefinition.WindowMatches"/>
    /// meczów, w których metryka była dostępna.
    /// </summary>
    public static TrainingGoalProgress Evaluate(TrainingGoalDefinition goal, IEnumerable<MatchMetricSnapshot> history)
    {
        var ordered = history
            .Select((s, i) => (Snapshot: s, Index: i))
            .OrderBy(x => x.Snapshot.PlayedUtc ?? DateTimeOffset.MinValue)
            .ThenBy(x => x.Index)
            .Select(x => x.Snapshot)
            .ToList();

        var withMetric = ordered
            .Where(s => s.Values.TryGetValue(goal.MetricId, out var v) && double.IsFinite(v))
            .ToList();

        var window = withMetric.TakeLast(goal.WindowMatches)
            .Select(s => new GoalMatchPoint(s.SessionId, s.PlayedUtc, s.Values[goal.MetricId], goal.IsMet(s.Values[goal.MetricId])))
            .ToList();

        var met = window.Count(p => p.Met);
        var remainingSlots = goal.WindowMatches - window.Count;
        GoalStatus status;
        if (window.Count == 0)
        {
            status = GoalStatus.NoData;
        }
        else if (met >= goal.RequiredMatches)
        {
            status = GoalStatus.Achieved;
        }
        else
        {
            status = GoalStatus.InProgress;
        }

        // Ile kolejnych udanych meczów brakuje (zakładając, że najstarsze wypadają z okna).
        int? matchesToGo = status == GoalStatus.Achieved ? 0 : MatchesNeeded(goal, window);

        double? average = window.Count > 0 ? window.Average(p => p.Value) : null;
        double? trend = Slope(withMetric.TakeLast(Math.Max(goal.WindowMatches * 2, 6)).Select(s => s.Values[goal.MetricId]).ToList());

        return new TrainingGoalProgress(goal, status, window, met, Math.Max(0, remainingSlots), matchesToGo, average, trend, TrendLabel(goal, trend));
    }

    private static int MatchesNeeded(TrainingGoalDefinition goal, IReadOnlyList<GoalMatchPoint> window)
    {
        // Symulacja: dokładamy udane mecze na koniec okna, najstarsze wypadają.
        var flags = window.Select(p => p.Met).ToList();
        for (var added = 1; added <= goal.WindowMatches; added++)
        {
            flags.Add(true);
            if (flags.Count > goal.WindowMatches)
            {
                flags.RemoveAt(0);
            }

            if (flags.Count(f => f) >= goal.RequiredMatches)
            {
                return added;
            }
        }

        return goal.WindowMatches;
    }

    /// <summary>Nachylenie regresji liniowej wartości względem numeru meczu (jednostka metryki na mecz).</summary>
    internal static double? Slope(IReadOnlyList<double> values)
    {
        if (values.Count < 3)
        {
            return null;
        }

        var n = values.Count;
        var meanX = (n - 1) / 2.0;
        var meanY = values.Average();
        double num = 0, den = 0;
        for (var i = 0; i < n; i++)
        {
            num += (i - meanX) * (values[i] - meanY);
            den += (i - meanX) * (i - meanX);
        }

        return den == 0 ? null : num / den;
    }

    private static string TrendLabel(TrainingGoalDefinition goal, double? slope)
    {
        if (slope is null)
        {
            return "za mało meczów na trend";
        }

        var scale = Math.Max(Math.Abs(goal.Target), 1e-9);
        var relative = slope.Value / scale;
        if (Math.Abs(relative) < 0.01)
        {
            return "stabilnie";
        }

        var improving = goal.Comparison == GoalComparison.AtLeast ? slope > 0 : slope < 0;
        return improving ? "poprawa" : "pogorszenie";
    }

    /// <summary>
    /// Plan na tydzień: do <paramref name="maxGoals"/> celów z najważniejszych rekomendacji, pomijając cele już
    /// osiągnięte. Ćwiczenia rozkładane są na dni treningowe, na zmianę między celami.
    /// </summary>
    public static TrainingPlan BuildPlan(
        IEnumerable<TrainingInsight> insights,
        IEnumerable<MatchMetricSnapshot> history,
        int maxGoals = 3,
        int trainingDays = 5)
    {
        var historyList = history.ToList();
        var progress = ForInsights(insights)
            .Select(g => Evaluate(g, historyList))
            .Where(p => p.Status != GoalStatus.Achieved)
            .Take(Math.Max(1, maxGoals))
            .ToList();

        var days = new List<TrainingPlanDay>();
        if (progress.Count > 0)
        {
            for (var d = 0; d < Math.Max(1, trainingDays); d++)
            {
                var items = new List<TrainingPlanItem>
                {
                    new("Rozgrzewka", new TrainingDrill("Rozgrzewka DM", 5, "Krótki rozruch ręki na botach, bez liczenia wyników.", WorkshopMaps.AimBotz)),
                };

                // Główny cel dnia rotuje; pozostałe cele dostają po jednym krótkim ćwiczeniu.
                for (var k = 0; k < progress.Count; k++)
                {
                    var goal = progress[(d + k) % progress.Count].Goal;
                    var drills = goal.Drills;
                    if (drills.Count == 0)
                    {
                        continue;
                    }

                    if (k == 0)
                    {
                        items.AddRange(drills.Select(x => new TrainingPlanItem(goal.Title, x)));
                    }
                    else
                    {
                        items.Add(new TrainingPlanItem(goal.Title, drills[d % drills.Count]));
                    }
                }

                days.Add(new TrainingPlanDay(d + 1, progress[d % progress.Count].Goal.Title, items, items.Sum(i => i.Drill.Minutes)));
            }
        }

        return new TrainingPlan(progress, days);
    }
}

/// <summary>Stałe nazwy metryk używane przez cele i wartości referencyjne.</summary>
public static class MetricIds
{
    public const string CounterStrafeGoodRatio = "counterStrafeGoodRatio";
    public const string MedianReactionTimeMs = "medianReactionTimeMs";
    public const string CrosshairWithin5Share = "crosshairWithin5Share";
    public const string Accuracy = "accuracy";
    public const string KastRate = "kastRate";
    public const string Adr = "adr";
    public const string OpeningSuccessRate = "openingSuccessRate";
    public const string UtilityGrenadesPerRound = "utilityGrenadesPerRound";
    public const string ScopedMedianRmsDeg = "scopedMedianRmsDeg";
    public const string StressToCalmRatio = "stressToCalmRatio";
    public const string HeadshotKillShare = "headshotKillShare";
    public const string KillDeathRatio = "killDeathRatio";
    public const string KillsPerRound = "killsPerRound";
}

/// <summary>Metryki jednego meczu gracza (wartości 0–1 dla udziałów).</summary>
public sealed record MatchMetricSnapshot(
    string SessionId,
    DateTimeOffset? PlayedUtc,
    IReadOnlyDictionary<string, double> Values,
    string? MapName = null)
{
    /// <summary>Buduje snapshot z wejścia silnika rekomendacji + opcjonalnych metryk spoza niego.</summary>
    public static MatchMetricSnapshot FromInput(
        string sessionId,
        DateTimeOffset? playedUtc,
        TrainingRecommendationInput input,
        string? mapName = null,
        double? headshotKillShare = null,
        double? killDeathRatio = null,
        double? killsPerRound = null)
    {
        var v = new Dictionary<string, double>(StringComparer.Ordinal);

        void Put(string key, double? value)
        {
            if (value is { } x && double.IsFinite(x))
            {
                v[key] = x;
            }
        }

        Put(MetricIds.CounterStrafeGoodRatio, input.CounterStrafeGoodRatio);
        Put(MetricIds.MedianReactionTimeMs, input.MedianReactionTimeMs);
        Put(MetricIds.CrosshairWithin5Share, input.CrosshairWithin5Share);
        Put(MetricIds.Accuracy, input.Accuracy);
        Put(MetricIds.KastRate, input.KastRate);
        Put(MetricIds.Adr, input.Adr);
        Put(MetricIds.OpeningSuccessRate, input.OpeningAttempts >= 2 ? input.OpeningSuccessRate : null);
        Put(MetricIds.UtilityGrenadesPerRound, input.Rounds >= 8 ? input.UtilityGrenadesPerRound : null);
        Put(MetricIds.ScopedMedianRmsDeg, input.ScopedMedianRmsDeg);
        Put(MetricIds.StressToCalmRatio, input.StressToCalmRatio);
        Put(MetricIds.HeadshotKillShare, headshotKillShare);
        Put(MetricIds.KillDeathRatio, killDeathRatio);
        Put(MetricIds.KillsPerRound, killsPerRound);
        return new MatchMetricSnapshot(sessionId, playedUtc, v, mapName);
    }
}

public enum GoalComparison
{
    /// <summary>Wartość ≥ próg (np. celność).</summary>
    AtLeast,

    /// <summary>Wartość ≤ próg (np. czas reakcji).</summary>
    AtMost,
}

public enum GoalStatus
{
    NoData,
    InProgress,
    Achieved,
}

public sealed record TrainingDrill(string Name, int Minutes, string Description, WorkshopMap? Map = null);

/// <summary>Mapa treningowa CS2 w Steam Workshop.</summary>
public sealed record WorkshopMap(string Name, string WorkshopId, string Purpose)
{
    public string Url => $"https://steamcommunity.com/sharedfiles/filedetails/?id={WorkshopId}";

    /// <summary>Otwiera stronę mapy bezpośrednio w kliencie Steam (subskrypcja jednym kliknięciem).</summary>
    public string SteamClientUrl => $"steam://url/CommunityFilePage/{WorkshopId}";
}

/// <summary>
/// Mapy treningowe CS2. Identyfikatory sprawdzone krzyżowo w co najmniej dwóch zestawieniach (XII 2026):
/// csdb.gg/workshop-maps, cs2flow.com/guides/best-cs2-workshop-maps, winio.ai (Best CS2 Workshop Maps 2026).
/// </summary>
public static class WorkshopMaps
{
    public static readonly WorkshopMap AimBotz = new("Aim Botz", "3070244462", "aim, first-shot, rozgrzewka");
    public static readonly WorkshopMap RecoilMaster = new("Recoil Master", "3100869952", "kontrola sprayu");
    public static readonly WorkshopMap FastAimReflex = new("Fast Aim / Reflex Training", "3070758981", "reakcja, flick");
    public static readonly WorkshopMap MovementHub = new("Movement Hub", "3355497176", "ruch, counter-strafe");
    public static readonly WorkshopMap YpracHub = new("Yprac Hub", "3070715607", "prefire, utility na mapach turniejowych");
    public static readonly WorkshopMap MiragePrefire = new("Mirage Prefire", "3267302800", "prefire, celownik na head level");

    public static IReadOnlyList<WorkshopMap> All { get; } = new[] { AimBotz, RecoilMaster, FastAimReflex, MovementHub, YpracHub, MiragePrefire };
}

public sealed record TrainingGoalDefinition(
    string Id,
    string MetricId,
    string Title,
    GoalComparison Comparison,
    double Target,
    int WindowMatches,
    int RequiredMatches,
    IReadOnlyList<string> TriggeredBy,
    IReadOnlyList<TrainingDrill> Drills,
    string? Note = null)
{
    public bool IsMet(double value) => Comparison == GoalComparison.AtLeast ? value >= Target : value <= Target;

    /// <summary>Opis progu po polsku, np. „≥ 60 % w 4 z 5 meczów”.</summary>
    public string Describe() =>
        $"{(Comparison == GoalComparison.AtLeast ? "≥" : "≤")} {MetricFormat.Format(MetricId, Target)} w {RequiredMatches} z {WindowMatches} meczów";
}

public sealed record GoalMatchPoint(string SessionId, DateTimeOffset? PlayedUtc, double Value, bool Met);

public sealed record TrainingGoalProgress(
    TrainingGoalDefinition Goal,
    GoalStatus Status,
    IReadOnlyList<GoalMatchPoint> Window,
    int MatchesMet,
    int EmptySlots,
    int? MatchesToGo,
    double? WindowAverage,
    double? TrendPerMatch,
    string TrendLabel);

public sealed record TrainingPlanItem(string GoalTitle, TrainingDrill Drill);

public sealed record TrainingPlanDay(int Day, string Focus, IReadOnlyList<TrainingPlanItem> Items, int TotalMinutes);

public sealed record TrainingPlan(IReadOnlyList<TrainingGoalProgress> Goals, IReadOnlyList<TrainingPlanDay> Days);

/// <summary>Formatowanie wartości metryk do UI (udziały w %, ms, stopnie).</summary>
public static class MetricFormat
{
    public static bool IsShare(string metricId) => metricId is
        MetricIds.CounterStrafeGoodRatio or MetricIds.CrosshairWithin5Share or MetricIds.Accuracy
        or MetricIds.KastRate or MetricIds.OpeningSuccessRate or MetricIds.HeadshotKillShare;

    public static string Format(string metricId, double value) => metricId switch
    {
        _ when IsShare(metricId) => (value * 100).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " %",
        MetricIds.MedianReactionTimeMs => value.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " ms",
        MetricIds.ScopedMedianRmsDeg => value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "°",
        MetricIds.StressToCalmRatio => "×" + value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
        MetricIds.Adr => value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture),
        _ => value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
    };
}
