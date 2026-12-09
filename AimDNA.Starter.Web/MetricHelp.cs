using AimDNA.Ingest;

namespace AimDNA.Starter.Web;

/// <summary>
/// Teksty podpowiedzi „i” przy liczbach w panelu: co mierzy metryka, jak ją czytać i jaka wartość jest dobra.
/// Progi „dobrej wartości” biorą się z <see cref="SkillBenchmarks"/> (te same, co na stronie Cele), a gdy metryki
/// tam nie ma, z opisu słownego. Skala profilu (0/100 pkt) jest dokładana w komponencie z danych scoringu meczu.
/// </summary>
/// <summary>Kotwice skali profilu (0 pkt / 100 pkt) dla składowej, do podpowiedzi metryki.</summary>
public sealed record MetricAnchor(double Poor, double Excellent, string Unit);

internal static class MetricHelp
{
    internal sealed record Entry(
        string Title,
        string What,
        string Good,
        bool? HigherIsBetter = null,
        string? BenchmarkId = null,
        string? ScoreMetric = null);

    private static readonly Dictionary<string, Entry> Entries = new(StringComparer.Ordinal)
    {
        ["overall"] = new(
            "Profil ogółem",
            "Średnia ważona pięciu wymiarów profilu: psychomotoryka, taktyka, walka, stres/tilt i strategia. Każdy wymiar to 0–100 pkt, liczony ze składowych z dema i logu myszy.",
            "70+ to mocny mecz, 40–70 przeciętny, poniżej 40 słaby. Porównuj z własną średnią, nie z innymi graczami.",
            HigherIsBetter: true),
        ["rt"] = new(
            "Czas reakcji (mediana)",
            "Mediana czasu od pierwszego momentu, gdy przeciwnik jest widoczny, do pierwszego strzału lub ruchu celownika w jego stronę. Liczone tylko dla starć, które przeszły filtry jakości (stąd „x z y starć zmierzonych”).",
            "Im niżej, tym lepiej. Ludzka reakcja wzrokowa to ok. 200–250 ms, w grze z namierzaniem celu typowo 300–450 ms.",
            HigherIsBetter: false,
            BenchmarkId: MetricIds.MedianReactionTimeMs,
            ScoreMetric: "ReactionTime.MedianAcceptedMs"),
        ["acc"] = new(
            "Celność",
            "Trafienia podzielone przez oddane strzały, ze wszystkich broni palnych. Spraye i strzały przez smoke obniżają wynik.",
            "Wyżej znaczy lepiej. Okolice 20–25 % to poziom wysokich rang, pro grają w okolicach 25 %.",
            HigherIsBetter: true,
            BenchmarkId: MetricIds.Accuracy,
            ScoreMetric: "Combat.Overall.Accuracy"),
        ["tilt"] = new(
            "Tilt-meter",
            "Odwrotność wymiaru „Stres / tilt” (100 − wynik wymiaru). Rośnie, gdy w starciach ręka drży bardziej niż w spokoju, a gra po przegranych rundach się pogarsza.",
            "Niżej znaczy spokojniej: poniżej 35 spokojna gra, 35–55 umiarkowane objawy, 55+ wyraźny tilt (warto zrobić przerwę).",
            HigherIsBetter: false),
        ["rating"] = new(
            "Rating 2.0",
            "Ocena meczu w stylu HLTV 2.0: łączy KAST, kille, śmierci i asysty na rundę, impact i ADR. Liczona otwartą formułą (Floppy/hltv-rating), więc może się różnić od wartości z HLTV.",
            "1.00 to średni gracz. Powyżej 1.10 dobry mecz, powyżej 1.30 bardzo dobry, poniżej 0.90 słabszy.",
            HigherIsBetter: true),
        ["hs"] = new(
            "Headshoty w trafieniach",
            "Jaki odsetek trafień wszedł w głowę. To nie to samo co HS % killi ze scoreboardu, bo liczy każde trafienie.",
            "Wyżej znaczy lepiej. 25–35 % trafień w głowę to dobry wynik przy karabinach.",
            HigherIsBetter: true),
        ["scopedRt"] = new(
            "Reakcja w lunecie",
            "Mediana czasu reakcji tylko dla starć, w których celowałeś przez lunetę (AWP, Scout).",
            "Niżej znaczy lepiej. Snajperzy na wysokim poziomie trzymają podobny czas jak bez lunety.",
            HigherIsBetter: false),
        ["scopedJitter"] = new(
            "Drżenie w lunecie",
            "Średni kwadratowy rozrzut celownika w stopniach, gdy stoisz w lunecie i czekasz na przeciwnika.",
            "Niżej znaczy stabilniej. Poniżej ok. 0,15° to bardzo spokojna ręka.",
            HigherIsBetter: false,
            BenchmarkId: MetricIds.ScopedMedianRmsDeg),
        ["xhairDeg"] = new(
            "Celownik vs głowa",
            "Kąt między celownikiem a głową przeciwnika w chwili, gdy go zobaczyłeś (mediana). Mierzy crosshair placement.",
            "Niżej znaczy lepiej. Poniżej 5° oznacza, że zwykle trzymasz celownik na wysokości głowy.",
            HigherIsBetter: false),
        ["xhair5"] = new(
            "Celownik w 5° od głowy",
            "Odsetek starć, w których w chwili zobaczenia wroga celownik był najwyżej 5° od jego głowy.",
            "Wyżej znaczy lepiej. Około 50 % to wysokie rangi, powyżej 60 % poziom pro.",
            HigherIsBetter: true,
            BenchmarkId: MetricIds.CrosshairWithin5Share),
        ["stress"] = new(
            "Drżenie: stres / spokój",
            "Ile razy większe jest drżenie myszy w starciach niż w spokojnych momentach rundy.",
            "Bliżej 1,0× znaczy, że stres nie psuje celowania. Powyżej 1,5× ręka wyraźnie się spina.",
            HigherIsBetter: false,
            BenchmarkId: MetricIds.StressToCalmRatio),
        ["shots"] = new(
            "Strzały / trafienia",
            "Wszystkie oddane strzały i te, które trafiły przeciwnika (z dema).",
            "Sama liczba nie jest oceną. Ważny jest stosunek, czyli celność."),
        ["csGood"] = new(
            "Dobre zatrzymanie (counter-strafe)",
            "Odsetek pierwszych strzałów po bieganiu oddanych przy prędkości do 0,6 × maksymalnej prędkości broni. Definicja zbliżona do Leetify.",
            "Wyżej znaczy lepiej. 65 % to dobre rangi, 80 % poziom pro.",
            HigherIsBetter: true,
            BenchmarkId: MetricIds.CounterStrafeGoodRatio,
            ScoreMetric: "Combat.CounterStrafe.LeetifyStyle.GoodRatio"),
        ["csAccurate"] = new(
            "Celne zatrzymanie",
            "Odsetek pierwszych strzałów po bieganiu oddanych poniżej 0,34 × maksymalnej prędkości, czyli tam, gdzie broń ma już pełną celność.",
            "Wyżej znaczy lepiej. Powyżej 40 % to bardzo czyste zatrzymania.",
            HigherIsBetter: true,
            ScoreMetric: "Combat.CounterStrafe.LeetifyStyle.AccurateRatio"),
        ["csStrict"] = new(
            "Pełne zatrzymanie",
            "Odsetek pierwszych strzałów po bieganiu oddanych prawie w bezruchu (do 5 u/s). Najsurowsza miara.",
            "Wyżej znaczy lepiej, ale nawet pro rzadko przekraczają 25–30 %.",
            HigherIsBetter: true,
            ScoreMetric: "Combat.CounterStrafe.CounterStrafeRate"),
        ["kast"] = new(
            "KAST",
            "Odsetek rund, w których miałeś kill, asystę, przeżyłeś albo twoja śmierć została pomszczona w 5 s.",
            "Wyżej znaczy lepiej. Około 70 % to solidny poziom.",
            HigherIsBetter: true,
            BenchmarkId: MetricIds.KastRate),
    };

    public static Entry? Get(string key) => Entries.GetValueOrDefault(key);

    /// <summary>Progi FACEIT 5/8/10/pro dla metryki, sformatowane do podpowiedzi; pusto, gdy brak benchmarku.</summary>
    public static IReadOnlyList<(string Tier, string Value)> Benchmarks(Entry entry)
    {
        if (entry.BenchmarkId is null || SkillBenchmarks.Find(entry.BenchmarkId) is not { } metric)
        {
            return Array.Empty<(string, string)>();
        }

        return SkillBenchmarks.Tiers
            .Select(t => (Tier: t, Value: metric.ForTier(t.Id)))
            .Where(x => x.Value is not null)
            .Select(x => (x.Tier.Label, FormatBenchmark(entry.BenchmarkId, x.Value!.Value)))
            .ToList();
    }

    private static string FormatBenchmark(string id, double v) => id switch
    {
        MetricIds.MedianReactionTimeMs => v.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + " ms",
        MetricIds.ScopedMedianRmsDeg => v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "°",
        MetricIds.StressToCalmRatio => v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "×",
        _ when v <= 1.0 => (v * 100).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " %",
        _ => v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)
    };
}
