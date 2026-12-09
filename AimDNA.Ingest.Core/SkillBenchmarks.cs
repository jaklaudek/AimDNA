namespace AimDNA.Ingest;

/// <summary>
/// Wartości referencyjne metryk dla poziomów FACEIT 5 / 8 / 10 i sceny pro.
/// <para>
/// UWAGA: to są wartości orientacyjne. Jedynie część liczb dla FACEIT 10 pochodzi z publicznej próbki
/// (MetaBot, grudzień 2026, 1 992 graczy LVL 10 / 55 431 meczów). Pozostałe są szacunkami autora,
/// interpolowanymi między publicznymi średnimi Premier a FACEIT 10, albo — dla metryk specyficznych dla AimDNA
/// (RT z fuzji mysz+demo, jitter, crosshair ≤ 5°) — dobranymi do progów reguł <see cref="TrainingRecommendations"/>.
/// Każdy próg ma pole <see cref="BenchmarkValue.IsEstimate"/> i <see cref="BenchmarkMetric.Source"/>; UI musi to pokazywać.
/// Popraw liczby w tym pliku, gdy zbierzesz własną próbkę graczy o znanym poziomie.
/// </para>
/// </summary>
public static class SkillBenchmarks
{
    public const string MetaBotSource =
        "MetaBot.gg „CS2 Stats by Level”, FACEIT LVL 10 (wszystkie regiony), stan 2 XII 2026 — https://metabot.gg/en/cs2/stats-by-level";

    public const string PremierInterpolation =
        "Szacunek: interpolacja między średnimi Premier (MetaBot, 7 182 meczów) a FACEIT LVL 10";

    public const string AuthorEstimate =
        "Szacunek autora AimDNA (brak publicznych danych per poziom); spójny z progami reguł rekomendacji";

    public static IReadOnlyList<SkillTier> Tiers { get; } = new[]
    {
        new SkillTier("faceit5", "FACEIT 5", 1, "/levels/faceit-5.svg"),
        new SkillTier("faceit8", "FACEIT 8", 2, "/levels/faceit-8.svg"),
        new SkillTier("faceit10", "FACEIT 10", 3, "/levels/faceit-10.svg"),
        new SkillTier("pro", "Pro (top-30)", 4, "/levels/pro.svg"),
    };

    public static IReadOnlyList<BenchmarkMetric> Metrics { get; } = new List<BenchmarkMetric>
    {
        new(MetricIds.Adr, "ADR (obrażenia/rundę)", HigherIsBetter: true, MetaBotSource + "; LVL 5/8 i pro: szacunek",
            new[] { Est("faceit5", 76), Est("faceit8", 81), Measured("faceit10", 86.7), Est("pro", 80) },
            "Pro mają niższe ADR niż FACEIT 10, bo grają z silniejszymi rywalami — porównanie z pro traktuj jako styl, nie cel liczbowy."),

        new(MetricIds.HeadshotKillShare, "HS % (killi w głowę)", true, MetaBotSource + "; LVL 5/8: " + PremierInterpolation,
            new[] { Est("faceit5", 0.43), Est("faceit8", 0.48), Measured("faceit10", 0.529), Est("pro", 0.50) }),

        new(MetricIds.KillDeathRatio, "K/D", true, MetaBotSource + "; LVL 5/8: " + PremierInterpolation,
            new[] { Est("faceit5", 1.00), Est("faceit8", 1.10), Measured("faceit10", 1.25), Est("pro", 1.08) }),

        new(MetricIds.KillsPerRound, "Kille/rundę", true, MetaBotSource + "; LVL 5/8: " + PremierInterpolation,
            new[] { Est("faceit5", 0.73), Est("faceit8", 0.77), Measured("faceit10", 0.81), Est("pro", 0.72) }),

        new(MetricIds.KastRate, "KAST", true, AuthorEstimate,
            new[] { Est("faceit5", 0.68), Est("faceit8", 0.70), Est("faceit10", 0.72), Est("pro", 0.73) }),

        new(MetricIds.MedianReactionTimeMs, "Mediana RT (spot → strzał)", false, AuthorEstimate + "; metryka własna AimDNA (fuzja mysz+demo)",
            new[] { Est("faceit5", 420), Est("faceit8", 370), Est("faceit10", 330), Est("pro", 290) }),

        new(MetricIds.CounterStrafeGoodRatio, "Counter-strafe (dobre strzały po ruchu)", true, AuthorEstimate + "; definicja zbliżona do Leetify",
            new[] { Est("faceit5", 0.55), Est("faceit8", 0.65), Est("faceit10", 0.72), Est("pro", 0.80) }),

        new(MetricIds.CrosshairWithin5Share, "Celownik ≤ 5° od głowy przy spocie", true, AuthorEstimate,
            new[] { Est("faceit5", 0.40), Est("faceit8", 0.50), Est("faceit10", 0.58), Est("pro", 0.65) }),

        new(MetricIds.Accuracy, "Celność (trafienia/strzały)", true, AuthorEstimate,
            new[] { Est("faceit5", 0.18), Est("faceit8", 0.21), Est("faceit10", 0.23), Est("pro", 0.25) }),

        new(MetricIds.OpeningSuccessRate, "Wygrane opening duels", true, AuthorEstimate,
            new[] { Est("faceit5", 0.46), Est("faceit8", 0.49), Est("faceit10", 0.52), Est("pro", 0.52) }),

        new(MetricIds.UtilityGrenadesPerRound, "Granaty/rundę", true, AuthorEstimate,
            new[] { Est("faceit5", 0.8), Est("faceit8", 1.0), Est("faceit10", 1.2), Est("pro", 1.5) }),
    }.AsReadOnly();

    public static BenchmarkMetric? Find(string metricId) =>
        Metrics.FirstOrDefault(m => string.Equals(m.MetricId, metricId, StringComparison.Ordinal));

    /// <summary>
    /// Porównuje średnie gracza z progami. Zwraca tylko metryki, dla których gracz ma wartość.
    /// Lista posortowana: najpierw największe odstawanie od wybranego poziomu docelowego.
    /// </summary>
    public static IReadOnlyList<BenchmarkComparison> Compare(
        IReadOnlyDictionary<string, double> playerValues,
        string targetTierId = "faceit10")
    {
        var result = new List<BenchmarkComparison>();
        foreach (var metric in Metrics)
        {
            if (!playerValues.TryGetValue(metric.MetricId, out var value) || !double.IsFinite(value))
            {
                continue;
            }

            result.Add(CompareOne(metric, value, targetTierId));
        }

        return result
            .OrderBy(c => c.RelativeGapToTarget ?? double.MaxValue)
            .ToList();
    }

    public static BenchmarkComparison CompareOne(BenchmarkMetric metric, double value, string targetTierId = "faceit10")
    {
        // Poziomy liczbowe bez „pro” — pro jest pokazywane obok, ale nie wpływa na „poziom gracza”.
        var ladder = metric.Values
            .Where(v => v.TierId != "pro")
            .OrderBy(v => TierRank(v.TierId))
            .ToList();

        SkillTier? reached = null;
        foreach (var b in ladder)
        {
            if (metric.IsAtOrBetter(value, b.Value))
            {
                reached = Tiers.First(t => t.Id == b.TierId);
            }
        }

        var target = metric.Values.FirstOrDefault(v => v.TierId == targetTierId);
        double? gap = null;
        double? relGap = null;
        if (target is not null)
        {
            // Dodatni gap = gracz lepszy od progu, ujemny = brakuje.
            gap = metric.HigherIsBetter ? value - target.Value : target.Value - value;
            relGap = target.Value == 0 ? null : gap / Math.Abs(target.Value);
        }

        var next = ladder.FirstOrDefault(b => !metric.IsAtOrBetter(value, b.Value));
        return new BenchmarkComparison(
            metric,
            value,
            reached,
            next is null ? null : Tiers.First(t => t.Id == next.TierId),
            next?.Value,
            gap,
            relGap,
            Verdict(metric, reached, next, relGap));
    }

    private static string Verdict(BenchmarkMetric metric, SkillTier? reached, BenchmarkValue? next, double? relGap)
    {
        if (reached is null)
        {
            return "poniżej FACEIT 5";
        }

        if (next is null)
        {
            return "na poziomie FACEIT 10 lub wyżej";
        }

        return relGap is < -0.10 ? $"poziom {reached.Label}, wyraźnie odstaje" : $"poziom {reached.Label}";
    }

    private static int TierRank(string tierId) => Tiers.First(t => t.Id == tierId).Rank;

    private static BenchmarkValue Est(string tier, double value) => new(tier, value, IsEstimate: true);

    private static BenchmarkValue Measured(string tier, double value) => new(tier, value, IsEstimate: false);
}

/// <param name="IconUrl">Ikona poziomu w wwwroot Web (FACEIT 5/8/10: SVG z Repeek/FACEIT Enhancer, GPL-3.0; pro: własna odznaka).</param>
public sealed record SkillTier(string Id, string Label, int Rank, string? IconUrl = null);

public sealed record BenchmarkValue(string TierId, double Value, bool IsEstimate);

public sealed record BenchmarkMetric(
    string MetricId,
    string Label,
    bool HigherIsBetter,
    string Source,
    IReadOnlyList<BenchmarkValue> Values,
    string? Note = null)
{
    public bool IsAtOrBetter(double value, double threshold) => HigherIsBetter ? value >= threshold : value <= threshold;

    public BenchmarkValue? ForTier(string tierId) => Values.FirstOrDefault(v => v.TierId == tierId);
}

/// <param name="ReachedTier">Najwyższy poziom FACEIT (5/8/10), którego próg gracz spełnia; null = poniżej FACEIT 5.</param>
/// <param name="GapToTarget">Różnica do progu docelowego w jednostkach metryki; ujemna = brakuje.</param>
/// <param name="RelativeGapToTarget">Gap / próg (ujemny = brakuje). Służy do sortowania „gdzie najbardziej odstajesz”.</param>
public sealed record BenchmarkComparison(
    BenchmarkMetric Metric,
    double PlayerValue,
    SkillTier? ReachedTier,
    SkillTier? NextTier,
    double? NextTierValue,
    double? GapToTarget,
    double? RelativeGapToTarget,
    string Verdict);
