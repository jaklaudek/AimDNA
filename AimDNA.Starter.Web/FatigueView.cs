namespace AimDNA.Starter.Web;

/// <summary><c>Analysis</c> block of the features JSON (fatigue part).</summary>
internal sealed class AnalysisRootJson
{
    public string? SchemaVersion { get; set; }
    public FatigueJson? Fatigue { get; set; }
}

internal sealed class FatigueJson
{
    public int Rounds { get; set; }
    public int HalfLengthRounds { get; set; }
    public string? HalfLengthSource { get; set; }
    public int OvertimeRounds { get; set; }
    public double LongRoundSeconds { get; set; }
    public int LongRounds { get; set; }
    public List<FatigueSegmentJson>? Segments { get; set; }
    public List<FatigueComparisonJson>? Comparisons { get; set; }
    public List<FatigueTrendJson>? Trends { get; set; }
    public int WorseSignals { get; set; }
    public int TendencySignals { get; set; }
    public string? Verdict { get; set; }
    public string? VerdictLabel { get; set; }
    public List<TrainingInsightJson>? Insights { get; set; }
}

internal sealed class FatigueSegmentJson
{
    public string? Key { get; set; }
    public string? Label { get; set; }
    public int Rounds { get; set; }
    public int RtSamples { get; set; }
    public double? MedianRtMs { get; set; }
    public int Shots { get; set; }
    public double? Accuracy { get; set; }
    public int Hits { get; set; }
    public double? HeadshotHitShare { get; set; }
    public int CounterStrafeEligible { get; set; }
    public double? CounterStrafeGoodRate { get; set; }
    public int PlacementSamples { get; set; }
    public double? MedianPlacementDeg { get; set; }
}

internal sealed class FatigueComparisonJson
{
    public string? Id { get; set; }
    public string? Label { get; set; }
    public string? BaselineKey { get; set; }
    public string? TestKey { get; set; }
    public string? Metric { get; set; }
    public double? RelativeChange { get; set; }
    public double? PValue { get; set; }
    public string? Verdict { get; set; }
}

internal sealed class FatigueTrendJson
{
    public string? Metric { get; set; }
    public string? Label { get; set; }
    public string? Unit { get; set; }
    public int Points { get; set; }
    public double? SlopePer10Min { get; set; }
}

/// <summary>One cell of the fatigue table: formatted value, sample size and the comparison verdict (test groups only).</summary>
internal sealed record FatigueCellDto(string Text, string? Sample, string? Verdict, string? Title);

internal sealed record FatigueRowDto(string Metric, string Label, IReadOnlyList<FatigueCellDto> Cells);

internal sealed record FatigueViewDto(
    string Verdict,
    string VerdictLabel,
    int Rounds,
    string HalfNote,
    IReadOnlyList<string> Columns,
    IReadOnlyList<FatigueRowDto> Rows,
    IReadOnlyList<TrainingInsightJson> Insights,
    string? TrendNote);

internal static class FatigueView
{
    private static readonly (string Key, string Label)[] ColumnOrder =
    {
        ("first_half", "1. połowa"),
        ("second_half", "2. połowa"),
        ("overtime", "Dogrywka"),
        ("after_short", "Po krótkiej rundzie"),
        ("after_long", "Po długiej rundzie")
    };

    private static readonly (string Metric, string Label)[] Metrics =
    {
        ("rt", "Czas reakcji"),
        ("accuracy", "Celność"),
        ("headshot", "Trafienia w głowę"),
        ("counter_strafe", "Counter-strafe"),
        ("placement", "Ustawienie celownika")
    };

    public static FatigueViewDto? Build(FatigueJson? f)
    {
        if (f?.Segments is not { Count: > 0 } segments)
        {
            return null;
        }

        var columns = ColumnOrder.Where(c => segments.Any(s => s.Key == c.Key)).ToList();
        var comparisons = f.Comparisons ?? new List<FatigueComparisonJson>();
        var rows = Metrics.Select(m => new FatigueRowDto(m.Metric, m.Label, columns.Select(c =>
        {
            var s = segments.First(x => x.Key == c.Key);
            var cmp = comparisons.FirstOrDefault(x => x.TestKey == c.Key && x.Metric == m.Metric);
            var (text, n) = Cell(s, m.Metric);
            string? title = cmp is null || cmp.Verdict is null or "insufficient_data"
                ? null
                : $"{cmp.Label}: {(cmp.RelativeChange is double r ? $"{r * 100:+0;-0}%" : "")}{(cmp.PValue is double p ? p < 0.001 ? ", p < 0.001" : $", p = {p:0.000}" : "")}";
            return new FatigueCellDto(text, n, cmp?.Verdict, title);
        }).ToList())).ToList();

        var halfNote = f.HalfLengthSource == "side_switch"
            ? $"Połowa = {f.HalfLengthRounds} rund (zmiana stron w demie)"
            : $"Połowa = {f.HalfLengthRounds} rund (domyślnie dla trybu)";
        halfNote += $" · długa runda ≥ {f.LongRoundSeconds:0} s ({f.LongRounds} w meczu)";
        var rt = f.Trends?.FirstOrDefault(t => t.Metric == "rt" && t.SlopePer10Min is not null);
        var trend = rt is null ? null : $"Trend czasu reakcji: {rt.SlopePer10Min:+0;-0;0} ms na 10 min gry (n = {rt.Points}).";
        return new FatigueViewDto(
            f.Verdict ?? "insufficient_data",
            f.VerdictLabel ?? "Za mało danych",
            f.Rounds,
            halfNote,
            columns.Select(c => c.Label).ToList(),
            rows,
            f.Insights ?? new List<TrainingInsightJson>(),
            trend);
    }

    private static (string Text, string? Sample) Cell(FatigueSegmentJson s, string metric) => metric switch
    {
        "rt" => (s.MedianRtMs is double rt ? $"{rt:0} ms" : "—", $"n {s.RtSamples}"),
        "accuracy" => (Pct(s.Accuracy), $"{s.Shots} strz."),
        "headshot" => (Pct(s.HeadshotHitShare), $"{s.Hits} traf."),
        "counter_strafe" => (Pct(s.CounterStrafeGoodRate), $"n {s.CounterStrafeEligible}"),
        _ => (s.MedianPlacementDeg is double d ? $"{d:0.0}°" : "—", $"n {s.PlacementSamples}")
    };

    private static string Pct(double? v) => v is double x ? $"{x * 100:0}%" : "—";
}
