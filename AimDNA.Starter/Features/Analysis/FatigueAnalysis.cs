namespace AimDNA.Starter;

/// <summary>One live round as seen by the fatigue analysis.</summary>
/// <param name="Segment">first_half / second_half / overtime.</param>
/// <param name="Half">1, 2 = regulation halves; 3, 4, … = overtime halves (MR3).</param>
/// <param name="MinuteFromStart">Minutes from the first live round start to this round's start (demo axis).</param>
/// <param name="LiveSeconds">Played time: freeze end (or round start) → round end; null when the round end is missing.</param>
/// <param name="AfterLongRound">Previous round was long; null for the first round or when its length is unknown.</param>
internal sealed record FatigueRoundRow(
    int RoundIndex,
    string Segment,
    int Half,
    string? Side,
    double MinuteFromStart,
    double? LiveSeconds,
    bool LongRound,
    bool? AfterLongRound,
    int Shots,
    int Hits,
    int HeadshotHits,
    int CounterStrafeEligible,
    int CounterStrafeGood,
    int RtSamples,
    double? MedianRtMs,
    int PlacementSamples,
    double? MedianPlacementDeg);

/// <summary>Pooled values of one group of rounds (samples pooled, not averaged per round).</summary>
internal sealed record FatigueSegmentStats(
    string Key,
    string Label,
    int Rounds,
    int RtSamples,
    double? MedianRtMs,
    int Shots,
    int Hits,
    double? Accuracy,
    int HeadshotHits,
    double? HeadshotHitShare,
    int CounterStrafeEligible,
    int CounterStrafeGood,
    double? CounterStrafeGoodRate,
    int PlacementSamples,
    double? MedianPlacementDeg);

/// <summary>
/// One metric compared between a baseline and a test group of rounds.
/// Verdict: worse / better (effect ≥ min relative change and p &lt; alpha), tendency_worse / tendency_better (effect only),
/// stable, insufficient_data (a group below the minimum sample size).
/// </summary>
internal sealed record FatigueComparison(
    string Id,
    string Label,
    string BaselineKey,
    string TestKey,
    string Metric,
    string MetricLabel,
    string Unit,
    bool HigherIsBetter,
    double? BaselineValue,
    double? TestValue,
    double? Delta,
    double? RelativeChange,
    int BaselineN,
    int TestN,
    string StatTest,
    double? PValue,
    string Verdict);

/// <summary>Theil–Sen slope of a metric against match time (per 10 minutes).</summary>
internal sealed record FatigueTrend(string Metric, string Label, string Unit, int Points, double? SlopePer10Min, string Note);

/// <summary>Backlog 4: does the player get worse during the match (2nd half, overtime, after long rounds)?</summary>
internal sealed record FatigueAnalysis(
    int Rounds,
    int HalfLengthRounds,
    string HalfLengthSource,
    int RegulationRounds,
    int OvertimeRounds,
    double LongRoundSeconds,
    int LongRounds,
    IReadOnlyList<FatigueSegmentStats> Segments,
    IReadOnlyList<FatigueComparison> Comparisons,
    IReadOnlyList<FatigueTrend> Trends,
    int WorseSignals,
    int TendencySignals,
    string Verdict,
    string VerdictLabel,
    IReadOnlyList<FatigueRoundRow> RoundList,
    IReadOnlyList<AnalysisInsight> Insights,
    string Note);

/// <summary>
/// Backlog 4 — fatigue during a match. Per live round: accepted reaction times (RT v2-FOV, needs sync), gun accuracy and
/// headshot share of hits (demo), counter-strafe "good" first shots (same definition as
/// <see cref="CounterStrafeLeetifyStyle"/>) and crosshair placement at engagement openings. Rounds are grouped into halves
/// (side switch of the local player, else the mode default), overtime and "after a long round"; groups are compared with a
/// Mann–Whitney U test (RT, placement) or a two-proportion z-test (rates). Trends = Theil–Sen slope vs match time.
/// </summary>
internal static class FatigueAnalyzer
{
    public const string FirstHalf = "first_half";
    public const string SecondHalf = "second_half";
    public const string Regulation = "regulation";
    public const string Overtime = "overtime";
    public const string AfterLong = "after_long";
    public const string AfterShort = "after_short";

    public static readonly IReadOnlyList<(string Key, string Label)> SegmentKeys = new[]
    {
        (FirstHalf, "1. połowa"),
        (SecondHalf, "2. połowa"),
        (Regulation, "Czas regulaminowy"),
        (Overtime, "Dogrywka"),
        (AfterLong, "Po długiej rundzie"),
        (AfterShort, "Po krótkiej rundzie")
    };

    /// <summary>(id, label, baseline, test) — the test group is the one where fatigue is expected.</summary>
    public static readonly IReadOnlyList<(string Id, string Label, string Baseline, string Test)> ComparisonPairs = new[]
    {
        ("half", "2. połowa vs 1. połowa", FirstHalf, SecondHalf),
        ("overtime", "Dogrywka vs czas regulaminowy", Regulation, Overtime),
        ("long_round", "Po długiej vs po krótkiej rundzie", AfterShort, AfterLong)
    };

    private const string Terrorist = "Terrorist";
    private const string CounterTerrorist = "CounterTerrorist";

    public static FatigueAnalysis? Compute(
        MatchInputs inputs,
        AnalysisConfig config,
        ReactionTimeResult? reactionTime,
        CombatFeatureSet? combat,
        IReadOnlyList<FovOnset>? openings,
        CounterStrafeThresholds counterStrafe)
    {
        var rounds = RoundTimeline.Build(inputs);
        if (rounds.Count == 0)
        {
            return null;
        }

        var msPerTick = inputs.Sync.MsPerTick;
        var originTick = rounds[0].StartTick;
        double Minutes(double tick) => (tick - originTick) * msPerTick / 60000d;

        // ---- per-round raw samples ----
        var rtByRound = new Dictionary<int, List<double>>();
        var rtPoints = new List<(double X, double Y)>();
        foreach (var s in reactionTime?.Samples ?? Array.Empty<ReactionTimeSample>())
        {
            if (s.Disposition != "accepted" || s.ReactionTimeMs is not double ms || inputs.RoundIndexAt(s.SpottedOnsetTick) is not int ri)
            {
                continue;
            }

            Add(rtByRound, ri, ms);
            rtPoints.Add((Minutes(s.SpottedOnsetTick), ms));
        }

        var placementByRound = new Dictionary<int, List<double>>();
        foreach (var o in openings ?? Array.Empty<FovOnset>())
        {
            if (o.RoundIndex is int ri)
            {
                Add(placementByRound, ri, o.AngleOffAxisDeg);
            }
        }

        var csByRound = new Dictionary<int, (int Eligible, int Good)>();
        foreach (var shot in CombatFeatures.ClassifyCounterStrafeShots(inputs, CombatFeatures.LocalGunShots(inputs), counterStrafe))
        {
            if (!shot.LeetifyEligible || inputs.RoundIndexAt(shot.Tick) is not int ri)
            {
                continue;
            }

            var (e, g) = csByRound.GetValueOrDefault(ri);
            csByRound[ri] = (e + 1, g + (shot.LeetifyGood ? 1 : 0));
        }

        var accuracyByRound = (combat?.ByRound ?? Array.Empty<AccuracyStats>()).ToDictionary(a => a.Key);

        // ---- halves ----
        var sides = rounds.Select(r => SideAt(inputs, r)).ToList();
        var (halfLength, halfSource) = HalfLength(inputs, sides, config);
        var regulation = 2 * halfLength;

        var rows = new List<FatigueRoundRow>();
        for (var i = 0; i < rounds.Count; i++)
        {
            var r = rounds[i];
            var idx = r.RoundIndex;
            var segment = idx <= halfLength ? FirstHalf : idx <= regulation ? SecondHalf : Overtime;
            var half = idx <= halfLength ? 1 : idx <= regulation ? 2 : 3 + (idx - regulation - 1) / 3;
            double? live = r.EndTick is int end ? Math.Round((end - (r.FreezeEndTick ?? r.StartTick)) * msPerTick / 1000d, 1) : null;
            var isLong = live is double l && l >= config.FatigueLongRoundSeconds;
            bool? afterLong = i == 0 || rows[i - 1].LiveSeconds is null ? null : rows[i - 1].LongRound;
            accuracyByRound.TryGetValue($"round_{idx}", out var acc);
            var cs = csByRound.GetValueOrDefault(idx);
            var rts = rtByRound.GetValueOrDefault(idx);
            var pl = placementByRound.GetValueOrDefault(idx);
            rows.Add(new FatigueRoundRow(
                idx,
                segment,
                half,
                sides[i] == Terrorist ? "T" : sides[i] == CounterTerrorist ? "CT" : null,
                Math.Round(Minutes(r.StartTick), 2),
                live,
                isLong,
                afterLong,
                acc?.Shots ?? 0,
                acc?.Hits ?? 0,
                acc?.HeadshotHits ?? 0,
                cs.Eligible,
                cs.Good,
                rts?.Count ?? 0,
                rts is null ? null : AnalysisMath.R(AnalysisMath.Median(rts), 1),
                pl?.Count ?? 0,
                pl is null ? null : AnalysisMath.R(AnalysisMath.Median(pl), 3)));
        }

        IEnumerable<FatigueRoundRow> InSegment(string key) => key switch
        {
            Regulation => rows.Where(x => x.Segment != Overtime),
            AfterLong => rows.Where(x => x.AfterLongRound == true),
            AfterShort => rows.Where(x => x.AfterLongRound == false),
            _ => rows.Where(x => x.Segment == key)
        };

        List<double> Pool(IEnumerable<FatigueRoundRow> rs, Dictionary<int, List<double>> by) =>
            rs.SelectMany(x => by.GetValueOrDefault(x.RoundIndex) ?? new List<double>()).ToList();

        var segments = SegmentKeys
            .Select(k => Stats(k.Key, k.Label, InSegment(k.Key).ToList(), rtByRound, placementByRound))
            .Where(s => s.Rounds > 0)
            .ToList();

        // ---- comparisons ----
        var comparisons = new List<FatigueComparison>();
        foreach (var (id, label, baseKey, testKey) in ComparisonPairs)
        {
            var b = segments.FirstOrDefault(s => s.Key == baseKey);
            var t = segments.FirstOrDefault(s => s.Key == testKey);
            if (b is null || t is null)
            {
                continue;
            }

            var bRows = InSegment(baseKey).ToList();
            var tRows = InSegment(testKey).ToList();
            comparisons.Add(Continuous(id, label, b, t, "rt", "Czas reakcji (mediana)", "ms", higherIsBetter: false,
                Pool(bRows, rtByRound), Pool(tRows, rtByRound), config.FatigueMinRtSamples, config));
            comparisons.Add(Proportion(id, label, b, t, "accuracy", "Celność", "%", b.Hits, b.Shots, t.Hits, t.Shots, config.FatigueMinShots, config));
            comparisons.Add(Proportion(id, label, b, t, "headshot", "Trafienia w głowę", "%", b.HeadshotHits, b.Hits, t.HeadshotHits, t.Hits,
                config.FatigueMinHits, config));
            comparisons.Add(Proportion(id, label, b, t, "counter_strafe", "Counter-strafe (dobre strzały)", "%", b.CounterStrafeGood,
                b.CounterStrafeEligible, t.CounterStrafeGood, t.CounterStrafeEligible, config.FatigueMinCounterStrafeShots, config));
            comparisons.Add(Continuous(id, label, b, t, "placement", "Ustawienie celownika (mediana)", "°", higherIsBetter: false,
                Pool(bRows, placementByRound), Pool(tRows, placementByRound), config.FatigueMinPlacementSamples, config));
        }

        // ---- trends ----
        var accuracyPoints = rows.Where(x => x.Shots >= 3).Select(x => (x.MinuteFromStart, 100d * x.Hits / x.Shots)).ToList();
        var trends = new List<FatigueTrend>
        {
            Trend("rt", "Czas reakcji", "ms / 10 min", rtPoints, config),
            Trend("accuracy", "Celność (rundy z ≥ 3 strzałami)", "p.p. / 10 min", accuracyPoints, config)
        };

        var worse = comparisons.Count(c => c.Verdict == "worse");
        var tendency = comparisons.Count(c => c.Verdict == "tendency_worse");
        var (verdict, verdictLabel) =
            comparisons.Count == 0 || comparisons.All(c => c.Verdict == "insufficient_data") ? ("insufficient_data", "Za mało danych")
            : worse >= 2 ? ("fatigue_likely", "Wyraźne oznaki zmęczenia")
            : worse == 1 || tendency >= 2 ? ("fatigue_possible", "Możliwe oznaki zmęczenia")
            : ("no_signal", "Brak oznak zmęczenia");

        return new FatigueAnalysis(
            rows.Count,
            halfLength,
            halfSource,
            regulation,
            rows.Count(x => x.Segment == Overtime),
            config.FatigueLongRoundSeconds,
            rows.Count(x => x.LongRound),
            segments,
            comparisons,
            trends,
            worse,
            tendency,
            verdict,
            verdictLabel,
            rows,
            Insights(comparisons, trends, verdict, config),
            "Halves from the local player's first side switch (else 12 rounds, 8 in Wingman); overtime = rounds after 2 × half " +
            "(MR3 halves). Long round = played time (freeze end → round end) ≥ LongRoundSeconds; 'after long' compares the next round. " +
            "RT = accepted RT v2-FOV samples (needs sync), accuracy/headshot from player_hurt per round, counter-strafe = good first shots " +
            "after running (CounterStrafeLeetifyStyle), placement = angle at engagement-opening FOV onsets. Samples are pooled per group; " +
            "Mann–Whitney U (normal approx., tie-corrected) for RT/placement, two-proportion z-test for rates; verdict needs both " +
            "|relative change| ≥ MinRelativeChange and p < Alpha. Halves are confounded with side (T/CT) and the opponents' economy; " +
            "one match gives small samples, so most verdicts are tendencies — aggregate over matches for claims.");
    }

    // ------------------------------------------------------------------ helpers

    private static void Add(Dictionary<int, List<double>> map, int key, double value)
    {
        if (!map.TryGetValue(key, out var list))
        {
            map[key] = list = new List<double>();
        }

        list.Add(value);
    }

    private static string? SideAt(MatchInputs inputs, RoundPhase r)
    {
        var from = r.FreezeEndTick ?? r.StartTick;
        var f = inputs.LocalFrames.FirstOrDefault(x => x.Tick >= from && x.Tick < r.NextStartTick && x.TeamSide is Terrorist or CounterTerrorist)
                ?? inputs.LocalFrames.FirstOrDefault(x => x.Tick >= r.StartTick && x.Tick < r.NextStartTick && x.TeamSide is Terrorist or CounterTerrorist);
        return f?.TeamSide;
    }

    internal static (int Length, string Source) HalfLength(MatchInputs inputs, IReadOnlyList<string?> sides, AnalysisConfig config)
    {
        if (config.FatigueHalfRounds is int fixedHalf and > 0)
        {
            return (fixedHalf, "config");
        }

        var first = sides.FirstOrDefault(s => s is not null);
        if (first is not null)
        {
            for (var i = 1; i < sides.Count; i++)
            {
                if (sides[i] is not null && sides[i] != first)
                {
                    // Round i + 1 (1-based) is the first on the other side; a switch at 4…16 is a halftime (MR3…MR15).
                    if (i is >= 3 and <= 15)
                    {
                        return (i, "side_switch");
                    }

                    break;
                }
            }
        }

        var wingman = AimDNA.Ingest.GameModeLabels.IsWingman(inputs.Demo.GameModeLabel);
        return (wingman ? 8 : 12, "mode_default");
    }

    private static FatigueSegmentStats Stats(
        string key,
        string label,
        IReadOnlyList<FatigueRoundRow> rows,
        Dictionary<int, List<double>> rtByRound,
        Dictionary<int, List<double>> placementByRound)
    {
        var rts = rows.SelectMany(x => rtByRound.GetValueOrDefault(x.RoundIndex) ?? new List<double>()).ToList();
        var pl = rows.SelectMany(x => placementByRound.GetValueOrDefault(x.RoundIndex) ?? new List<double>()).ToList();
        var shots = rows.Sum(x => x.Shots);
        var hits = rows.Sum(x => x.Hits);
        var hs = rows.Sum(x => x.HeadshotHits);
        var csE = rows.Sum(x => x.CounterStrafeEligible);
        var csG = rows.Sum(x => x.CounterStrafeGood);
        return new FatigueSegmentStats(
            key,
            label,
            rows.Count,
            rts.Count,
            AnalysisMath.R(AnalysisMath.Median(rts), 1),
            shots,
            hits,
            AnalysisMath.Share(hits, shots),
            hs,
            AnalysisMath.Share(hs, hits),
            csE,
            csG,
            AnalysisMath.Share(csG, csE),
            pl.Count,
            AnalysisMath.R(AnalysisMath.Median(pl), 3));
    }

    private static FatigueComparison Continuous(
        string id, string label, FatigueSegmentStats b, FatigueSegmentStats t,
        string metric, string metricLabel, string unit, bool higherIsBetter,
        IReadOnlyList<double> baseline, IReadOnlyList<double> test, int minN, AnalysisConfig config)
    {
        var bv = AnalysisMath.Median(baseline);
        var tv = AnalysisMath.Median(test);
        double? p = baseline.Count >= minN && test.Count >= minN ? FatigueStats.MannWhitneyP(baseline, test) : null;
        return Build(id, label, b, t, metric, metricLabel, unit, higherIsBetter, bv, tv, baseline.Count, test.Count, "mann_whitney_u", p, minN,
            config, digits: unit == "ms" ? 1 : 3);
    }

    private static FatigueComparison Proportion(
        string id, string label, FatigueSegmentStats b, FatigueSegmentStats t,
        string metric, string metricLabel, string unit,
        int bx, int bn, int tx, int tn, int minN, AnalysisConfig config)
    {
        double? bv = bn == 0 ? null : bx / (double)bn;
        double? tv = tn == 0 ? null : tx / (double)tn;
        double? p = bn >= minN && tn >= minN ? FatigueStats.TwoProportionP(bx, bn, tx, tn) : null;
        return Build(id, label, b, t, metric, metricLabel, unit, higherIsBetter: true, bv, tv, bn, tn, "two_proportion_z", p, minN, config, digits: 4);
    }

    private static FatigueComparison Build(
        string id, string label, FatigueSegmentStats b, FatigueSegmentStats t,
        string metric, string metricLabel, string unit, bool higherIsBetter,
        double? bv, double? tv, int bn, int tn, string test, double? p, int minN, AnalysisConfig config, int digits)
    {
        double? delta = bv is double x && tv is double y ? y - x : null;
        double? rel = delta is double d && bv is double bb && Math.Abs(bb) > 1e-9 ? d / Math.Abs(bb) : null;
        string verdict;
        if (bn < minN || tn < minN || delta is null)
        {
            verdict = "insufficient_data";
        }
        else
        {
            var worse = higherIsBetter ? delta < 0 : delta > 0;
            var effect = rel is double r ? Math.Abs(r) >= config.FatigueMinRelativeChange : Math.Abs(delta.Value) > 0;
            var significant = p is double pv && pv < config.FatigueAlpha;
            verdict = !effect ? "stable"
                : significant ? (worse ? "worse" : "better")
                : worse ? "tendency_worse" : "tendency_better";
        }

        return new FatigueComparison(
            id, label, b.Key, t.Key, metric, metricLabel, unit, higherIsBetter,
            AnalysisMath.R(bv, digits), AnalysisMath.R(tv, digits), AnalysisMath.R(delta, digits), AnalysisMath.R(rel, 4),
            bn, tn, test, AnalysisMath.R(p, 4), verdict);
    }

    private static FatigueTrend Trend(string metric, string label, string unit, IReadOnlyList<(double X, double Y)> points, AnalysisConfig config)
    {
        if (points.Count < config.FatigueMinTrendPoints)
        {
            return new FatigueTrend(metric, label, unit, points.Count, null, $"Za mało punktów (< {config.FatigueMinTrendPoints}).");
        }

        var slope = FatigueStats.TheilSenSlope(points);
        return new FatigueTrend(metric, label, unit, points.Count, AnalysisMath.R(slope * 10d, 2),
            "Theil–Sen: mediana nachyleń między parami punktów (odporna na pojedyncze odstające rundy).");
    }

    private static IReadOnlyList<AnalysisInsight> Insights(
        IReadOnlyList<FatigueComparison> comparisons, IReadOnlyList<FatigueTrend> trends, string verdict, AnalysisConfig config)
    {
        var list = new List<AnalysisInsight>();
        foreach (var c in comparisons.Where(c => c.Verdict is "worse" or "tendency_worse"))
        {
            var strong = c.Verdict == "worse";
            var where = c.Id switch
            {
                "half" => "w 2. połowie",
                "overtime" => "w dogrywce",
                _ => "po długich rundach"
            };
            var what = c.Metric switch
            {
                "rt" => "Wolniejsza reakcja",
                "accuracy" => "Spadek celności",
                "headshot" => "Mniej trafień w głowę",
                "counter_strafe" => "Słabszy counter-strafe",
                _ => "Gorsze ustawienie celownika"
            };
            list.Add(new AnalysisInsight(
                $"fatigue-{c.Id}-{c.Metric}",
                "Zmęczenie",
                $"{what} {where}",
                $"{c.MetricLabel}: {Format(c.TestValue, c.Unit)} vs {Format(c.BaselineValue, c.Unit)} " +
                $"(n = {c.TestN} / {c.BaselineN}{(c.PValue is double p ? p < 0.001 ? ", p < 0.001" : $", p = {p:0.000}" : "")}" +
                $"{(strong ? "" : ", różnica nieistotna statystycznie — obserwuj w kolejnych meczach")}). " + Tip(c.Id),
                strong ? "warning" : "info"));
        }

        if (trends.FirstOrDefault(t => t.Metric == "rt") is { SlopePer10Min: double rtSlope } && rtSlope >= config.FatigueRtTrendMsPer10Min)
        {
            list.Add(new AnalysisInsight("fatigue-trend-rt", "Zmęczenie",
                "Reakcja zwalnia z upływem meczu",
                $"Czas reakcji rośnie średnio o {rtSlope:0} ms na każde 10 minut gry. Krótka przerwa na zmianie stron i nawodnienie pomagają utrzymać tempo.",
                "info"));
        }

        if (verdict == "no_signal")
        {
            list.Add(new AnalysisInsight("fatigue-stable", "Zmęczenie",
                "Stabilna forma w trakcie meczu",
                "Reakcja, celność i counter-strafe nie pogarszają się w 2. połowie ani po długich rundach."));
        }

        return list;
    }

    private static string Format(double? v, string unit) => v is not double x ? "—"
        : unit == "%" ? $"{x * 100:0.#}%"
        : unit == "ms" ? $"{x:0} ms"
        : $"{x:0.0}{unit}";

    private static string Tip(string id) => id switch
    {
        "half" => "Na zmianie stron zrób krótką przerwę: wstań, rozluźnij dłoń i nadgarstek, napij się wody; pierwszą rundę 2. połowy zacznij od pewnego kąta.",
        "overtime" => "Przed dogrywką weź kilka spokojnych oddechów i graj prostsze, sprawdzone zagrania zamiast ryzykownych peeków.",
        _ => "Po długiej rundzie wykorzystaj freeze time na rozluźnienie dłoni i spokojny zakup; nie bierz pierwszego pojedynku bez przygotowania."
    };
}

/// <summary>Small, dependency-free statistics used by the fatigue analysis.</summary>
internal static class FatigueStats
{
    /// <summary>Two-sided p of the Mann–Whitney U test (normal approximation, tie correction, continuity correction).</summary>
    public static double MannWhitneyP(IReadOnlyList<double> a, IReadOnlyList<double> b)
    {
        int n1 = a.Count, n2 = b.Count, n = n1 + n2;
        if (n1 == 0 || n2 == 0)
        {
            return 1d;
        }

        var all = a.Select(v => (v, g: 0)).Concat(b.Select(v => (v, g: 1))).OrderBy(x => x.v).ToList();
        var ranks = new double[n];
        double tieSum = 0;
        for (var i = 0; i < n;)
        {
            var j = i;
            while (j + 1 < n && all[j + 1].v == all[i].v)
            {
                j++;
            }

            var rank = (i + j) / 2d + 1d;
            for (var k = i; k <= j; k++)
            {
                ranks[k] = rank;
            }

            double t = j - i + 1;
            tieSum += t * t * t - t;
            i = j + 1;
        }

        var r1 = 0d;
        for (var k = 0; k < n; k++)
        {
            if (all[k].g == 0)
            {
                r1 += ranks[k];
            }
        }

        var u1 = r1 - n1 * (n1 + 1) / 2d;
        var mu = n1 * n2 / 2d;
        var variance = n1 * n2 / 12d * ((n + 1) - tieSum / (n * (double)(n - 1)));
        if (variance <= 0)
        {
            return 1d;
        }

        var z = Math.Max(0, Math.Abs(u1 - mu) - 0.5) / Math.Sqrt(variance);
        return Math.Clamp(2d * (1d - NormalCdf(z)), 0d, 1d);
    }

    /// <summary>Two-sided p of the pooled two-proportion z-test.</summary>
    public static double TwoProportionP(int x1, int n1, int x2, int n2)
    {
        if (n1 == 0 || n2 == 0)
        {
            return 1d;
        }

        var pooled = (x1 + x2) / (double)(n1 + n2);
        var se = Math.Sqrt(pooled * (1 - pooled) * (1d / n1 + 1d / n2));
        if (se <= 0)
        {
            return 1d;
        }

        var z = Math.Abs(x1 / (double)n1 - x2 / (double)n2) / se;
        return Math.Clamp(2d * (1d - NormalCdf(z)), 0d, 1d);
    }

    /// <summary>Median of pairwise slopes (points with equal X are skipped).</summary>
    public static double? TheilSenSlope(IReadOnlyList<(double X, double Y)> points)
    {
        var slopes = new List<double>();
        for (var i = 0; i < points.Count; i++)
        {
            for (var j = i + 1; j < points.Count; j++)
            {
                var dx = points[j].X - points[i].X;
                if (Math.Abs(dx) > 1e-9)
                {
                    slopes.Add((points[j].Y - points[i].Y) / dx);
                }
            }
        }

        return AnalysisMath.Median(slopes);
    }

    /// <summary>Standard normal CDF via erf (Abramowitz–Stegun 7.1.26, |error| &lt; 1.5e-7).</summary>
    public static double NormalCdf(double z) => 0.5d * (1d + Erf(z / Math.Sqrt(2d)));

    private static double Erf(double x)
    {
        var sign = Math.Sign(x);
        x = Math.Abs(x);
        const double a1 = 0.254829592, a2 = -0.284496736, a3 = 1.421413741, a4 = -1.453152027, a5 = 1.061405429, p = 0.3275911;
        var t = 1d / (1d + p * x);
        var y = 1d - ((((a5 * t + a4) * t + a3) * t + a2) * t + a1) * t * Math.Exp(-x * x);
        return sign * y;
    }
}
