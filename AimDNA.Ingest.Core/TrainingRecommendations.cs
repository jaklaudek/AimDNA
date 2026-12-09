namespace AimDNA.Ingest;

/// <summary>
/// Lightweight DSS rule engine: 3–7 actionable training insights in Polish from Profile + Role + combat/psychomotor signals.
/// Rules are heuristics for the thesis dashboard — not ML.
/// </summary>
public static class TrainingRecommendations
{
    public const int MinInsights = 3;
    public const int MaxInsights = 7;

    public static IReadOnlyList<TrainingInsight> Evaluate(TrainingRecommendationInput input)
    {
        var hits = new List<(double Priority, TrainingInsight Insight)>();

        void Add(double priority, string id, string area, string title, string detail, string severity = "info") =>
            hits.Add((priority, new TrainingInsight(id, area, title, detail, severity)));

        var kast = input.KastRate;
        var adr = input.Adr;
        if (kast is < 0.65 && adr is >= 85)
        {
            Add(10, "kast-adr-mismatch", "Spójność rund",
                "Wysoki ADR przy niskim KAST",
                "Robisz dużo obrażeń, ale w wielu rundach nie ma killi/asyst/przeżycia/trade'u. Ćwicz trade'owanie (okno ~5 s) i dogrywanie fragów zamiast samego damagu — cel: KAST ≥ 70 %.");
        }
        else if (kast is < 0.70)
        {
            Add(9, "low-kast", "Spójność rund",
                "Niski KAST — niespójny wkład rundowy",
                $"KAST {Pct(kast)}: w części rund nie ma żadnego wkładu (K/A/S/T). Cel treningowy: asysta lub trade w rundach, w których nie dostajesz killi; śledź KAST ≥ 70 %.");
        }

        if (input.OpeningDeaths >= 3 && input.OpeningKills <= input.OpeningDeaths
            && (input.OpeningSuccessRate is null or < 0.45 || input.OpeningAttempts >= 4))
        {
            Add(8.5, "opening-deaths", "Entry / opening",
                "Częste śmierci na openingu",
                $"Openingi {input.OpeningKills}/{input.OpeningDeaths}. Ćwicz peeki z utility (flash/smoke) i pre-aim kątów na mapie meczu — mniej solo entry bez informacji.");
        }
        else if (input.OpeningAttemptRate is >= 0.28 && input.OpeningSuccessRate is < 0.40)
        {
            Add(8, "opening-rate-fail", "Entry / opening",
                "Dużo openingów, mało sukcesów",
                "Wchodzisz w pierwsze duels często, ale przegrywasz je. Ogranicz force-peeki; graj entry z graczem tradingującym za tobą.");
        }

        if (input.ClutchSituations >= 3 && input.ClutchWinRate is < 0.25)
        {
            Add(7.5, "clutch-lose", "Clutch",
                "Słabe clutche 1vX",
                $"Wygrane clutche: {input.ClutchWins}/{input.ClutchSituations}. Trening 1v1/1v2 na aim mapach + zarządzanie czasem bomby; unikaj rushy w 1vX.");
        }

        var scopedJitter = input.ScopedMedianRmsDeg;
        var rt = input.MedianReactionTimeMs;
        if (scopedJitter is >= 0.08 && rt is >= 420)
        {
            Add(9.5, "scoped-jitter-rt", "Psychomotoryka",
                "Drżenie w lunecie + wolny RT",
                $"Scoped RMS {scopedJitter:0.###}° i mediana RT {rt:0} ms. Sesje scoped-still (AWP/Scout) na spokojny crosshair + krótkie DM na pierwszy strzał po spotcie.");
        }
        else if (scopedJitter is >= 0.09)
        {
            Add(7, "scoped-jitter", "Psychomotoryka",
                "Wysokie drżenie przy lunecie",
                $"Scoped RMS {scopedJitter:0.###}°. Ćwicz stabilizację w zoome (niska czułość lunety / zoom_sensitivity_ratio) przez 10–15 min przed meczem.");
        }
        else if (rt is >= 450)
        {
            Add(7, "slow-rt", "Psychomotoryka",
                "Wolny czas reakcji",
                $"Mediana RT {rt:0} ms. Krótkie bloki deathmatchu z naciskiem na pierwszy strzał po zobaczeniu modelu — cel poniżej 350 ms.");
        }

        if (input.CalmRmsDeg is >= 0.12)
        {
            Add(6.5, "calm-jitter", "Psychomotoryka",
                "Duże drżenie ręki w spokoju",
                $"Calm RMS {input.CalmRmsDeg:0.###}°. Sprawdź podkładkę/sensor i napięcie barku; krótkie aim routiny bez sprayu przed rankingiem.");
        }

        if (input.Accuracy is < 0.18 && input.Shots is >= 80)
        {
            Add(6, "low-accuracy", "Celność",
                "Niska celność przy dużej liczbie strzałów",
                $"Celność {Pct(input.Accuracy)} przy {input.Shots} strzałach. Mniej sprayu w biegu; counter-strafe przed pierwszym strzałem (ćwiczenie stop-shoot).");
        }

        if (input.CounterStrafeGoodRatio is < 0.45 && input.CounterStrafeEligible is >= 15)
        {
            Add(6.2, "counter-strafe", "Taktyka ruchu",
                "Słaby counter-strafe",
                $"Dobre strzały po biegu: {Pct(input.CounterStrafeGoodRatio)}. Ćwicz A/D stop → strzał na pustej mapie, potem DM.");
        }

        if (input.CrosshairWithin5Share is < 0.40 && input.CrosshairWithin5Share is not null)
        {
            Add(5.8, "crosshair-placement", "Pre-aim",
                "Celownik daleko od head level przy onsecie",
                $"Tylko {Pct(input.CrosshairWithin5Share)} onsetów ≤ 5° od głowy. Pre-aim common angles na mapie meczu w trybie replay/workshop.");
        }

        if (input.StressToCalmRatio is >= 1.6)
        {
            Add(5.5, "tilt-stress", "Tilt / stres",
                "Silny wzrost drżenia po stresie",
                $"Stres/spokój RMS ×{input.StressToCalmRatio:0.00}. Po deathach rób reset (util/info) zamiast force-peek; krótkie przerwy co 5–6 rund.");
        }

        if (input.PsychomotorScore is < 40)
        {
            Add(5, "psycho-low", "Profil",
                "Słaba psychomotoryka w profilu",
                $"Wymiar psychomotoryki {input.PsychomotorScore:0.0}/100. Priorytet: RT + jitter (scoped i calm), zanim wejdziesz w taktykę utility.");
        }

        if (input.CombatScore is < 40 && adr is < 70)
        {
            Add(4.8, "combat-low", "Walka",
                "Niski wymiar walki i ADR",
                $"Walka {input.CombatScore:0.0}/100, ADR {adr:0.0}. Blok DM rifle + fokus na first-bullet accuracy; mierz ADR ≥ 75.");
        }

        if (input.UtilityGrenadesPerRound is < 0.6 && input.Rounds is >= 12)
        {
            Add(4.5, "low-util", "Utility",
                "Mało granatów na rundę",
                $"~{input.UtilityGrenadesPerRound:0.00} granatów/rundę. Ucz 2–3 lineupy flash/smoke na mapę meczu i rzucaj je co mid-round.");
        }

        if (input.SurvivalRate is < 0.25 && kast is >= 0.70)
        {
            Add(4.2, "low-survive", "Pozycjonowanie",
                "Niskie przeżycie przy przyzwoitym KAST",
                "Giniesz często, ale dokładasz asysty/trade. Pracuj nad timingiem peeka i odrotowaniem po pierwszym kontakcie.");
        }

        if (hits.Count < MinInsights)
        {
            Add(1.2, "warmup-dm", "Rozgrzewka",
                "Stała rozgrzewka przed meczem",
                "5–10 min DM (first shot) + 5 min spray transfer na jedną broń z meczu — powtarzalna rutyna przed Premier/Faceit.");
        }

        if (hits.Count < MinInsights)
        {
            Add(1.1, "vod-one-round", "Analiza VOD",
                "Przejrzyj 3 rundy z deathów",
                "W dashboardzie wybierz rundy ze śmiercią bez trade'u i sprawdź na radarze pozycję — jedna korekta pozycji na sesję.");
        }

        if (hits.Count < MinInsights)
        {
            Add(1.0, "kast-habit", "Nawyki",
                "Cel sesji: KAST + trade",
                "W kolejnym meczu pilnuj jednego nawyku: po deathcie kolegi trade w 5 s albo asysta utility — buduje KAST i Impact.");
        }

        return hits
            .OrderByDescending(h => h.Priority)
            .Select(h => h.Insight)
            .GroupBy(i => i.Id)
            .Select(g => g.First())
            .Take(MaxInsights)
            .ToList();
    }

    private static string Pct(double? share) =>
        share.HasValue ? (share.Value <= 1.0001 ? share.Value * 100 : share.Value).ToString("0.0") + " %" : "—";
}

public sealed record TrainingRecommendationInput(
    int Rounds,
    double? KastRate,
    double? Adr,
    double? SurvivalRate,
    int OpeningKills,
    int OpeningDeaths,
    int OpeningAttempts,
    double? OpeningAttemptRate,
    double? OpeningSuccessRate,
    int ClutchSituations,
    int ClutchWins,
    double? ClutchWinRate,
    double? UtilityGrenadesPerRound,
    double? MedianReactionTimeMs,
    double? ScopedMedianRmsDeg,
    double? CalmRmsDeg,
    double? StressToCalmRatio,
    double? Accuracy,
    int? Shots,
    double? CounterStrafeGoodRatio,
    int? CounterStrafeEligible,
    double? CrosshairWithin5Share,
    double? PsychomotorScore,
    double? CombatScore,
    double? OverallScore);

public sealed record TrainingInsight(
    string Id,
    string Area,
    string Title,
    string Detail,
    string Severity);
