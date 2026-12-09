using System.Globalization;
using System.Text.Json.Serialization;

namespace AimDNA.Starter;

/// <summary>
/// Rule-based player archetypes (no ML). Each archetype is a short list of weighted rules over the five 0-100 profile dimensions
/// and over demo-derived <see cref="RoleFeatures"/>; a rule compares one metric with a fixed threshold. The assessment lists
/// every rule with the observed value, so "why this archetype" is always explainable and reproducible from the JSON.
/// Thresholds are documented heuristics anchored on typical CS2 rates, not population fits.
/// </summary>
internal static class PlayerArchetypes
{
    public const string Version = "archetypes-v1";

    /// <summary>An archetype needs at least this share of the weight of its available rules to be reported.</summary>
    public const double MinScore = 0.6d;

    /// <summary>Share of an archetype's total rule weight that must be computable from the data.</summary>
    public const double MinCoverage = 0.5d;

    public const int MinSideRounds = 4;
    public const int MinMateSamples = 100;
    public const int ReferenceRounds = 16;
    public const double HighConfidence = 0.8d;
    public const double MediumConfidence = 0.6d;

    public const string BalancedId = "balanced";

    private static readonly IReadOnlyDictionary<string, MetricDef> Metrics = BuildMetrics();

    public static IReadOnlyList<ArchetypeDef> Definitions { get; } = BuildDefinitions();

    public static ArchetypeAssessment Assess(
        ProfileDimensions dimensions,
        IReadOnlyList<ProfileDimensionBreakdown> breakdown,
        MatchFeaturesReport report,
        RoleFeatures? role)
    {
        var input = new ArchetypeInput(dimensions, breakdown, report, role);
        var rounds = role?.Rounds ?? 0;
        var sampleFactor = rounds > 0 ? Math.Min(1d, rounds / (double)ReferenceRounds) : 0.5d;

        var matches = new List<ArchetypeMatch>();
        foreach (var def in Definitions)
        {
            matches.Add(Evaluate(def, input, sampleFactor));
        }

        var ranked = matches
            .OrderByDescending(m => m.Eligible)
            .ThenByDescending(m => m.Score)
            .ThenBy(m => Array.FindIndex(Definitions.ToArray(), d => d.Id == m.Id))
            .ToList();

        var eligible = ranked.Where(m => m.Eligible).ToList();
        var primary = eligible.FirstOrDefault();
        var secondary = eligible.Skip(1).FirstOrDefault();
        var notes = new List<string>
        {
            "Ocena z jednego meczu: role to tendencje widoczne w tych rundach, nie stałe cechy gracza.",
            "Reguły bez danych są pomijane, a wynik liczony jest z pozostałych wag; pokrycie pokazuje, jaka część wag mogła zostać oceniona."
        };
        if (role is null)
        {
            notes.Add("Brak metryk ról (demo bez migawek rund): oceniono tylko reguły oparte na wymiarach profilu.");
        }
        else if (role.Rounds < ReferenceRounds)
        {
            notes.Add($"Przeanalizowano tylko {role.Rounds} rund (odniesienie: {ReferenceRounds}); pewność jest proporcjonalnie obniżona.");
        }

        if (primary is null)
        {
            var coverage = ranked.Count == 0 ? 0d : ranked.Average(m => m.Coverage);
            var balanced = BalancedMatch(sampleFactor, coverage, ranked.FirstOrDefault());
            return new ArchetypeAssessment(Version, balanced, null, ranked, rounds, notes);
        }

        return new ArchetypeAssessment(Version, primary, secondary, ranked, rounds, notes);
    }

    private static ArchetypeMatch BalancedMatch(double sampleFactor, double coverage, ArchetypeMatch? best)
    {
        var confidence = Math.Round(0.5d * sampleFactor * coverage, 2);
        var nearest = best is null ? "" : $" Najbliżej było: {best.Name} ({best.Score * 100:0}% reguł, poniżej progu {MinScore * 100:0}%).";
        return new ArchetypeMatch(
            BalancedId,
            "Zbalansowany gracz",
            "Żaden z wyraźnych profili nie spełnił progu reguł: gracz nie wyróżnia się jedną rolą w tym meczu." + nearest,
            0d,
            Math.Round(coverage, 2),
            confidence,
            ConfidenceLabel(confidence, null),
            false,
            Array.Empty<ArchetypeRuleResult>(),
            "Brak profilu powyżej progu.");
    }

    private static ArchetypeMatch Evaluate(ArchetypeDef def, ArchetypeInput input, double sampleFactor)
    {
        var results = new List<ArchetypeRuleResult>();
        foreach (var rule in def.Rules)
        {
            var metric = Metrics[rule.Metric];
            var value = metric.Resolve(input);
            bool? passed = value.HasValue
                ? rule.Comparison == RuleComparison.AtLeast ? value.Value >= rule.Threshold : value.Value <= rule.Threshold
                : null;
            results.Add(new ArchetypeRuleResult(
                rule.Id,
                rule.Label,
                rule.Metric,
                metric.Label,
                rule.Comparison == RuleComparison.AtLeast ? ">=" : "<=",
                rule.Threshold,
                value.HasValue ? Math.Round(value.Value, 3) : null,
                metric.Unit,
                passed,
                rule.Weight,
                rule.Required,
                value.HasValue,
                rule.Rationale));
        }

        var totalWeight = results.Sum(r => r.Weight);
        var availableWeight = results.Where(r => r.Available).Sum(r => r.Weight);
        var passedWeight = results.Where(r => r.Passed == true).Sum(r => r.Weight);
        var score = availableWeight > 0 ? passedWeight / availableWeight : 0d;
        var coverage = totalWeight > 0 ? availableWeight / totalWeight : 0d;
        var requiredOk = results.Where(r => r.Required).All(r => r.Passed == true);
        var eligible = requiredOk && coverage >= MinCoverage && score >= MinScore;
        var confidence = Math.Round(score * coverage * sampleFactor, 2);
        var passedCount = results.Count(r => r.Passed == true);
        var availableCount = results.Count(r => r.Available);
        var summary = $"Spełnione {passedCount}/{availableCount} reguł (waga {passedWeight:0.#}/{availableWeight:0.#}), pokrycie danych {coverage * 100:0}%.";
        return new ArchetypeMatch(
            def.Id,
            def.Name,
            def.Description,
            Math.Round(score, 3),
            Math.Round(coverage, 3),
            confidence,
            ConfidenceLabel(confidence, def.MaxConfidence),
            eligible,
            results,
            summary);
    }

    internal static string ConfidenceLabel(double confidence, string? cap)
    {
        var label = confidence >= HighConfidence ? "wysoka" : confidence >= MediumConfidence ? "średnia" : "niska";
        return cap is not null && Rank(label) > Rank(cap) ? cap : label;
    }

    private static int Rank(string label) => label switch { "wysoka" => 2, "średnia" => 1, _ => 0 };

    private static IReadOnlyList<ArchetypeDef> BuildDefinitions() => new[]
    {
        new ArchetypeDef("entry", "Agresywny entry fragger",
            "Wchodzi pierwszy w pojedynki otwierające rundę i robi to z dodatnim bilansem. Pierwszy kontakt z przeciwnikiem następuje wcześnie, a skuteczność w walce jest co najmniej solidna.",
            new[]
            {
                Rule("opening-rate", "Udział w pojedynkach otwierających", "role.openingAttemptRate", RuleComparison.AtLeast, 0.30, 3, true,
                    "Przeciętny gracz uczestniczy w ok. 0,20 pojedynku otwierającego na rundę (2 z 10 graczy); 0,30 = 1,5× średnia."),
                Rule("opening-success", "Wygrywane pojedynki otwierające", "role.openingSuccessRate", RuleComparison.AtLeast, 0.50, 2, false,
                    "Bilans 50% to poziom neutralny; entry powinien go nie psuć."),
                Rule("early-contact", "Wczesny pierwszy kontakt (mediana)", "role.firstContactSec", RuleComparison.AtMost, 30, 2, false,
                    "Kontakt do 30 s od końca freeze time = gra o inicjatywę, nie czekanie na przeciwnika."),
                Rule("combat", "Wymiar Walka", "dim.combat", RuleComparison.AtLeast, 55, 1, false,
                    "Wymiar Walka co najmniej powyżej środka skali (50)."),
            }),
        new ArchetypeDef("trader", "Trader (zamyka wymiany)",
            "Gra blisko drużyny i mści zabitych kolegów w ciągu kilku sekund; wiele jego zabójstw to wymiany, a własne śmierci rzadko są pierwsze w rundzie.",
            new[]
            {
                Rule("trade-share", "Udział zabójstw będących wymianą", "role.tradeKillShare", RuleComparison.AtLeast, 0.25, 3, true,
                    "W typowym meczu ok. 15-20% zabójstw to wymiany; 0,25 oznacza wyraźnie częściej."),
                Rule("trade-conversion", "Skuteczność wymian (po śmierci kolegi)", "role.tradeConversionRate", RuleComparison.AtLeast, 0.30, 2, false,
                    "Co trzecia śmierć kolegi (przy twoim życiu) kończy się twoim zabójstwem zabójcy."),
                Rule("mates-close", "Blisko drużyny (mediana odległości do najbliższego kolegi, T)", "role.t.nearestMateM", RuleComparison.AtMost, 15, 2, false,
                    "Wymiana wymaga bycia w zasięgu 5 s od kolegi; 15 m to kilka kroków wspólnego natarcia."),
                Rule("not-opening", "Rzadko otwiera pojedynki", "role.openingAttemptRate", RuleComparison.AtMost, 0.25, 1, false,
                    "Trader nie jest pierwszym wchodzącym: poniżej 1,25× średniej."),
            }),
        new ArchetypeDef("support", "Wsparcie / utility",
            "Wyróżnia się użyciem granatów: dużo flashy, które realnie oślepiają przeciwników, asysty z flasha i obrażenia z utility.",
            new[]
            {
                Rule("grenades", "Granaty na rundę", "role.grenadesPerRound", RuleComparison.AtLeast, 1.8, 2, true,
                    "Pełny zestaw utility to 3-4 granaty na rundę po zakupie; średnia graczy ok. 1,5, 1,8 = ponadprzeciętna."),
                Rule("flashes", "Flashe na rundę", "role.flashesPerRound", RuleComparison.AtLeast, 0.8, 2, false,
                    "Ponad 0,8 flasha na rundę oznacza regularne rzucanie (nie tylko 1 flash w rundach pełnego zakupu)."),
                Rule("blind-time", "Sekundy oślepienia przeciwników na rundę", "role.enemyBlindPerRound", RuleComparison.AtLeast, 1.0, 2, false,
                    "Co najmniej 1 s oślepienia wrogów na rundę uśrednione po meczu."),
                Rule("flash-assists", "Asysty z flasha na rundę", "role.flashAssistsPerRound", RuleComparison.AtLeast, 0.10, 2, false,
                    "Jedna asysta z flasha na 10 rund."),
                Rule("util-damage", "Obrażenia z utility na rundę", "role.utilityDamagePerRound", RuleComparison.AtLeast, 10, 1, false,
                    "Obrażenia z HE/molotova na rundę (typowo 5-10)."),
            }),
        new ArchetypeDef("awper", "AWPer",
            "Regularnie gra z karabinem snajperskim i zdobywa nim istotną część zabójstw.",
            new[]
            {
                Rule("awp-rounds", "Udział rund z użyciem AWP", "role.awpRoundShare", RuleComparison.AtLeast, 0.30, 3, true,
                    "AWP kupowane w co najmniej co trzeciej rundzie (kosztuje 4750 $, więc to świadoma rola)."),
                Rule("awp-kills", "Udział zabójstw z AWP", "role.awpKillShare", RuleComparison.AtLeast, 0.30, 2, false,
                    "Co najmniej 30% zabójstw z AWP."),
                Rule("sniper-shots", "Udział strzałów ze snajperki", "role.sniperShotShare", RuleComparison.AtLeast, 0.15, 1, false,
                    "Snajperka trzymana w ręku w istotnej części strzelaniny (AWP/SSG/auto-snajperki)."),
            }),
        new ArchetypeDef("lurker", "Lurker",
            "Po stronie T gra z dala od reszty drużyny i wchodzi w kontakt później niż koledzy, najczęściej od tyłu.",
            new[]
            {
                Rule("far-from-team", "Odległość do najbliższego kolegi po stronie T (mediana)", "role.t.nearestMateM", RuleComparison.AtLeast, 22, 3, true,
                    "Drużyna w natarciu trzyma się zwykle w ok. 10-15 m; 22 m i więcej = osobna ścieżka."),
                Rule("lone-share", "Udział czasu z najbliższym kolegą dalej niż 25 m (T)", "role.t.loneShare", RuleComparison.AtLeast, 0.40, 2, false,
                    "Samotność jest cechą trwałą, nie chwilowym rozciągnięciem drużyny."),
                Rule("late-contact", "Późny pierwszy kontakt po stronie T (mediana)", "role.t.firstContactSec", RuleComparison.AtLeast, 35, 2, false,
                    "Kontakt po 35 s od startu = nie uczestniczy w pierwszym starciu."),
                Rule("late-kills", "Udział zabójstw po 45 s rundy (T)", "role.t.lateKillShare", RuleComparison.AtLeast, 0.40, 1, false,
                    "Zabójstwa z flanki zdarzają się w późniejszej fazie rundy."),
                Rule("not-opening", "Rzadko otwiera pojedynki", "role.openingAttemptRate", RuleComparison.AtMost, 0.20, 1, false,
                    "Poniżej średniej udziału w pojedynkach otwierających."),
            }),
        new ArchetypeDef("anchor", "Kotwica (anchor)",
            "Po stronie CT zajmuje pozycję i niewiele się przemieszcza; kontakt przychodzi późno, a zabójstwa padają w drugiej części rundy.",
            new[]
            {
                Rule("holds-position", "Dystans przebyty do pierwszego kontaktu po stronie CT (mediana)", "role.ct.pathM", RuleComparison.AtMost, 60, 3, true,
                    "Dojście ze spawnu CT na pozycję to ok. 40-60 m; dłuższa trasa do pierwszego kontaktu oznacza rotacje i aktywną grę, nie utrzymywanie miejsca."),
                Rule("late-contact", "Późny pierwszy kontakt po stronie CT (mediana)", "role.ct.firstContactSec", RuleComparison.AtLeast, 30, 2, false,
                    "Kotwica czeka na natarcie, więc kontakt przychodzi po 30 s."),
                Rule("late-kills", "Udział zabójstw po 45 s rundy (CT)", "role.ct.lateKillShare", RuleComparison.AtLeast, 0.40, 1, false,
                    "Duża część zabójstw to obrona pozycji w późnej fazie."),
                Rule("with-team", "Nie odcięty od drużyny (odległość do kolegi CT, mediana)", "role.ct.nearestMateM", RuleComparison.AtMost, 25, 1, false,
                    "Kotwica gra w obrębie swojego miejsca, nie jako lurker po stronie CT."),
            }),
        new ArchetypeDef("clutcher", "Clutcher",
            "Często zostaje ostatni przy życiu i wygrywa takie rundy częściej niż można oczekiwać.",
            new[]
            {
                Rule("situations", "Liczba sytuacji clutch", "role.clutchSituations", RuleComparison.AtLeast, 3, 2, true,
                    "Co najmniej 3 sytuacje w meczu, aby wskaźnik w ogóle coś znaczył."),
                Rule("win-rate", "Wygrane clutche / sytuacje", "role.clutchWinRate", RuleComparison.AtLeast, 0.35, 3, false,
                    "Clutche 1vX wygrywa się zwykle w ok. 15-25% (mieszanka 1v1 i 1v2+); 35% to wyraźnie lepiej."),
                Rule("wins", "Wygrane clutche (liczba)", "role.clutchWins", RuleComparison.AtLeast, 2, 2, false,
                    "Co najmniej dwa wygrane."),
                Rule("composure", "Wymiar Stres/tilt", "dim.stressTilt", RuleComparison.AtLeast, 60, 1, false,
                    "Spokój pod presją."),
            }),
        new ArchetypeDef("aimer", "Precyzyjny celowniczy",
            "Wyróżnia się mechaniką: szybka reakcja, stabilna ręka i dobre ułożenie celownika.",
            new[]
            {
                Rule("psychomotor", "Wymiar Psychomotoryka", "dim.psychomotor", RuleComparison.AtLeast, 68, 3, true,
                    "Tak jak w poprzedniej wersji reguły (68)."),
                Rule("tactical", "Wymiar Taktyka (celownik, counter-strafe)", "dim.tactical", RuleComparison.AtLeast, 62, 2, false,
                    "Dobre ułożenie celownika i zatrzymanie przy strzale."),
                Rule("combat", "Wymiar Walka", "dim.combat", RuleComparison.AtLeast, 55, 1, false,
                    "Mechanika przekłada się na wynik w walce."),
            }),
        new ArchetypeDef("strategist", "Strateg (proxy IGL)",
            "Gra zgodnie z ekonomią drużyny, korzysta z utility i trzyma się kolegów. To tylko proxy: nie widzimy komend głosowych, więc pewność jest ograniczona do niskiej.",
            new[]
            {
                Rule("strategic", "Wymiar Strategia", "dim.strategic", RuleComparison.AtLeast, 65, 3, true,
                    "Zgodność zakupów z drużyną i dyscyplina ekonomiczna."),
                Rule("utility", "Granaty na rundę", "role.grenadesPerRound", RuleComparison.AtLeast, 1.8, 2, false,
                    "Wykorzystuje utility jak lider przygotowujący akcje."),
                Rule("with-team", "Blisko drużyny (T, mediana odległości)", "role.t.nearestMateM", RuleComparison.AtMost, 20, 2, false,
                    "Prowadzi grupę zamiast grać osobno."),
                Rule("not-opening", "Nie szuka pojedynków otwierających", "role.openingAttemptRate", RuleComparison.AtMost, 0.20, 1, false,
                    "Lider rzadko poświęca się w pierwszym starciu."),
                Rule("kast", "KAST", "role.kast", RuleComparison.AtLeast, 0.70, 1, false,
                    "Stały wkład w rundy (zabójstwo, asysta, przeżycie lub wymiana)."),
            },
            MaxConfidence: "niska"),
        new ArchetypeDef("tilt", "Podatny na tilt",
            "Pod presją (obrażenia, flash) jego celowanie wyraźnie się pogarsza lub reaguje impulsywnie.",
            new[]
            {
                Rule("stress-dim", "Wymiar Stres/tilt", "dim.stressTilt", RuleComparison.AtMost, 40, 3, true,
                    "Tilt-meter co najmniej 60 (poprzednia reguła: wymiar < 40)."),
                Rule("stress-ratio", "Drżenie pod stresem / w spokoju (RMS)", "jitter.stressRatio", RuleComparison.AtLeast, 1.5, 2, false,
                    "Pogorszenie stabilności ręki o połowę lub więcej."),
                Rule("anticipation", "Strzały przed widocznością wroga", "rt.anticipationShare", RuleComparison.AtLeast, 0.30, 1, false,
                    "Impulsywność: ponad 30% starć rozpoczętych strzałem przed ujrzeniem wroga."),
            }),
    };

    private static ArchetypeRuleDef Rule(
        string id, string label, string metric, RuleComparison cmp, double threshold, double weight, bool required, string rationale) =>
        new(id, label, metric, cmp, threshold, weight, required, rationale);

    private static IReadOnlyDictionary<string, MetricDef> BuildMetrics()
    {
        double? Dim(ArchetypeInput i, string key, double value) =>
            i.Breakdown.FirstOrDefault(b => b.Dimension == key) is { ComponentsUsed: > 0 } ? value : null;

        double? Side(ArchetypeInput i, bool t, Func<SideRoleStats, double?> pick, bool needMates = false)
        {
            var side = t ? i.Role?.T : i.Role?.Ct;
            if (side is null || side.Rounds < MinSideRounds || (needMates && side.MateSamples < MinMateSamples))
            {
                return null;
            }

            return pick(side);
        }

        var all = new MetricDef[]
        {
            new("dim.psychomotor", "Psychomotoryka", "pkt", i => Dim(i, ProfilerKeys.Psychomotor, i.Dimensions.Psychomotor)),
            new("dim.tactical", "Taktyka", "pkt", i => Dim(i, ProfilerKeys.Tactical, i.Dimensions.Tactical)),
            new("dim.combat", "Walka", "pkt", i => Dim(i, ProfilerKeys.Combat, i.Dimensions.Combat)),
            new("dim.stressTilt", "Stres / tilt", "pkt", i => Dim(i, ProfilerKeys.StressTilt, i.Dimensions.StressTilt)),
            new("dim.strategic", "Strategia", "pkt", i => Dim(i, ProfilerKeys.Strategic, i.Dimensions.Strategic)),
            new("jitter.stressRatio", "Drżenie stres/spokój", "×",
                i => i.Report.Jitter is { StressWindows: >= 10 } j ? j.StressToCalmRmsRatio : null),
            new("rt.anticipationShare", "Udział anticipation", "udział",
                i => i.Report.ReactionTime is { EngagementCount: >= 10 } rt ? rt.AnticipationCount / (double)rt.EngagementCount : null),
            new("role.openingAttemptRate", "Pojedynki otwierające / runda", "/rundę",
                i => i.Role is { Rounds: >= 8 } r ? r.Opening.AttemptRate : null),
            new("role.openingSuccessRate", "Wygrane pojedynki otwierające", "udział", i => i.Role?.Opening.SuccessRate),
            new("role.tradeKillShare", "Zabójstwa będące wymianą", "udział", i => i.Role?.Trades.TradeKillShare),
            new("role.tradeConversionRate", "Skuteczność wymian", "udział", i => i.Role?.Trades.TradeConversionRate),
            new("role.clutchSituations", "Sytuacje clutch", "szt.", i => i.Role is null ? null : i.Role.Clutch.Situations),
            new("role.clutchWins", "Wygrane clutche", "szt.", i => i.Role is null ? null : i.Role.Clutch.Wins),
            new("role.clutchWinRate", "Skuteczność clutchy", "udział", i => i.Role?.Clutch.WinRate),
            new("role.grenadesPerRound", "Granaty / runda", "/rundę", i => i.Role?.Utility.GrenadesPerRound),
            new("role.flashesPerRound", "Flashe / runda", "/rundę", i => i.Role?.Utility.FlashesPerRound),
            new("role.enemyBlindPerRound", "Oślepienie wrogów", "s/rundę", i => i.Role?.Utility.EnemyBlindSecondsPerRound),
            new("role.flashAssistsPerRound", "Asysty z flasha / runda", "/rundę", i => i.Role?.Utility.FlashAssistsPerRound),
            new("role.utilityDamagePerRound", "Obrażenia z utility / runda", "HP/rundę", i => i.Role?.Utility.UtilityDamagePerRound),
            new("role.awpRoundShare", "Rundy z AWP", "udział", i => i.Role is { Rounds: >= 8 } r ? r.Weapons.AwpRoundShare : null),
            new("role.awpKillShare", "Zabójstwa z AWP", "udział", i => i.Role?.Weapons.AwpKillShare),
            new("role.sniperShotShare", "Strzały ze snajperki", "udział", i => i.Role?.Weapons.SniperShotShare),
            new("role.kast", "KAST", "udział", i => i.Role?.KastRate),
            new("role.firstContactSec", "Pierwszy kontakt (mediana)", "s", i =>
                Median(new[] { i.Role?.T.MedianFirstContactSec, i.Role?.Ct.MedianFirstContactSec })),
            new("role.t.nearestMateM", "Odległość do kolegi (T)", "m", i => Side(i, true, s => s.MedianNearestMateDistM, true)),
            new("role.t.loneShare", "Czas samotny (T)", "udział", i => Side(i, true, s => s.LoneShare, true)),
            new("role.t.firstContactSec", "Pierwszy kontakt (T)", "s", i => Side(i, true, s => s.MedianFirstContactSec)),
            new("role.t.lateKillShare", "Zabójstwa po 45 s (T)", "udział", i => Side(i, true, s => s.LateKillShare)),
            new("role.ct.pathM", "Dystans do kontaktu (CT)", "m", i => Side(i, false, s => s.MedianPathBeforeContactM)),
            new("role.ct.firstContactSec", "Pierwszy kontakt (CT)", "s", i => Side(i, false, s => s.MedianFirstContactSec)),
            new("role.ct.lateKillShare", "Zabójstwa po 45 s (CT)", "udział", i => Side(i, false, s => s.LateKillShare)),
            new("role.ct.nearestMateM", "Odległość do kolegi (CT)", "m", i => Side(i, false, s => s.MedianNearestMateDistM, true)),
        };
        return all.ToDictionary(m => m.Key);
    }

    private static double? Median(IEnumerable<double?> values)
    {
        var list = values.Where(v => v.HasValue).Select(v => v!.Value).OrderBy(v => v).ToList();
        if (list.Count == 0)
        {
            return null;
        }

        var mid = list.Count / 2;
        return list.Count % 2 == 1 ? list[mid] : (list[mid - 1] + list[mid]) / 2d;
    }

    private static class ProfilerKeys
    {
        public const string Psychomotor = PlayerProfileScorer.PsychomotorKey;
        public const string Tactical = PlayerProfileScorer.TacticalKey;
        public const string Combat = PlayerProfileScorer.CombatKey;
        public const string StressTilt = PlayerProfileScorer.StressTiltKey;
        public const string Strategic = PlayerProfileScorer.StrategicKey;
    }

    private sealed record MetricDef(string Key, string Label, string Unit, Func<ArchetypeInput, double?> Resolve);

    private sealed record ArchetypeInput(
        ProfileDimensions Dimensions,
        IReadOnlyList<ProfileDimensionBreakdown> Breakdown,
        MatchFeaturesReport Report,
        RoleFeatures? Role);
}

internal enum RuleComparison
{
    AtLeast,
    AtMost
}

internal sealed record ArchetypeRuleDef(
    string Id,
    string Label,
    string Metric,
    RuleComparison Comparison,
    double Threshold,
    double Weight,
    bool Required,
    string Rationale);

internal sealed record ArchetypeDef(
    string Id,
    string Name,
    string Description,
    IReadOnlyList<ArchetypeRuleDef> Rules,
    string? MaxConfidence = null);

/// <param name="Passed">null when the metric is unavailable (the rule is skipped).</param>
internal sealed record ArchetypeRuleResult(
    string Id,
    string Label,
    string Metric,
    string MetricLabel,
    string Comparison,
    double Threshold,
    double? Value,
    string Unit,
    bool? Passed,
    double Weight,
    bool Required,
    bool Available,
    string Rationale);

/// <param name="Score">Weight of passed rules / weight of rules with data (0-1).</param>
/// <param name="Coverage">Weight of rules with data / total weight.</param>
/// <param name="Confidence">Score × coverage × min(1, rounds / 16); the label is capped for archetypes that are only proxies.</param>
internal sealed record ArchetypeMatch(
    string Id,
    string Name,
    string Description,
    double Score,
    double Coverage,
    double Confidence,
    string ConfidenceLabel,
    bool Eligible,
    IReadOnlyList<ArchetypeRuleResult> Rules,
    string Summary);

internal sealed record ArchetypeAssessment(
    string Version,
    ArchetypeMatch Primary,
    ArchetypeMatch? Secondary,
    IReadOnlyList<ArchetypeMatch> Candidates,
    int RoundsAnalysed,
    IReadOnlyList<string> Notes)
{
    [JsonIgnore]
    public string PrimaryName => Primary.Name;

    public string Format() => string.Create(CultureInfo.InvariantCulture,
        $"{Primary.Name} ({Primary.ConfidenceLabel}){(Secondary is null ? "" : " + " + Secondary.Name)}");
}
