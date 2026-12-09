using System.Text.Json;

namespace AimDNA.Starter;

/// <summary>
/// Thresholds of the "advanced analysis" layer: spray/recoil, crosshair placement quality,
/// flick over/undershoot with a sensitivity hint, and results split by round context. All values are first-version
/// heuristics for the thesis; they are kept in <see cref="FeatureConfig.Analysis"/> so they can be tuned without code.
/// </summary>
internal sealed record AnalysisConfig
{
    // ---- 1. Spray / recoil ----
    /// <summary>Shots of one automatic weapon count as one spray when they are at most this many cycle times apart.</summary>
    public double SprayMaxGapCycles { get; init; } = 1.6d;
    /// <summary>Extra slack (ms) on the spray gap for the 64-tick quantisation of <c>weapon_fire</c> (15.6 ms).</summary>
    public double SprayGapSlackMs { get; init; } = 20d;
    public int SprayMinShots { get; init; } = 4;
    /// <summary>Bullets compared against the pattern (the first bullets of a spray carry most of the recoil climb).</summary>
    public int SprayMaxBulletsCompared { get; init; } = 15;
    /// <summary>Vertical compensation ratio (mouse pull-down / pattern climb) below this = under-compensation.</summary>
    public double SprayUnderCompensationRatio { get; init; } = 0.75d;
    public double SprayOverCompensationRatio { get; init; } = 1.25d;
    public int SprayMinSpraysForVerdict { get; init; } = 3;
    /// <summary>Optional JSON with recoil patterns overriding the built-in approximations (see <see cref="RecoilPatternLibrary"/>).</summary>
    public string? RecoilPatternsPath { get; init; }

    // ---- 2. Crosshair placement ----
    /// <summary>Duel outcome window after the engagement-opening FOV onset.</summary>
    public double PlacementOutcomeWindowMs { get; init; } = 3000d;
    public double PlacementCloseMaxUnits { get; init; } = 600d;
    public double PlacementMidMaxUnits { get; init; } = 1500d;
    /// <summary>|median signed pitch offset| above this is reported as a vertical bias (crosshair too low / high).</summary>
    public double PlacementVerticalBiasDeg { get; init; } = 1.5d;
    public int PlacementMinEngagements { get; init; } = 8;

    // ---- 3. Flick over/undershoot ----
    public double FlickMinAmplitudeDeg { get; init; } = 2d;
    /// <summary>Signed error / required angle beyond ±this classifies the flick as over- or undershoot.</summary>
    public double FlickRelativeTolerance { get; init; } = 0.08d;
    public int FlickMinAimedForAdvice { get; init; } = 15;
    /// <summary>Median gain (moved / required) at or above this suggests lowering the sensitivity.</summary>
    public double FlickHighGain { get; init; } = 1.08d;
    public double FlickLowGain { get; init; } = 0.92d;
    /// <summary>Advice never moves the sensitivity by more than this fraction in one step.</summary>
    public double FlickMaxSensitivityStep { get; init; } = 0.15d;

    // ---- 5. Round context ----
    public int ContextMinRoundsForInsight { get; init; } = 3;

    // ---- 4. Fatigue during the match ----
    /// <summary>Rounds per regulation half; null = local player's first side switch, else 12 (8 in Wingman).</summary>
    public int? FatigueHalfRounds { get; init; }
    /// <summary>Played time (freeze end → round end) that makes a round "long": the last ~25 s of the 1:55 round timer or a long post-plant.</summary>
    public double FatigueLongRoundSeconds { get; init; } = 90d;
    /// <summary>Significance level of the group comparisons (Mann–Whitney U / two-proportion z).</summary>
    public double FatigueAlpha { get; init; } = 0.05d;
    /// <summary>Smallest |relative change| reported as a difference (smaller = "stable").</summary>
    public double FatigueMinRelativeChange { get; init; } = 0.10d;
    public int FatigueMinRtSamples { get; init; } = 5;
    public int FatigueMinShots { get; init; } = 30;
    public int FatigueMinHits { get; init; } = 10;
    public int FatigueMinCounterStrafeShots { get; init; } = 8;
    public int FatigueMinPlacementSamples { get; init; } = 5;
    public int FatigueMinTrendPoints { get; init; } = 8;
    /// <summary>RT trend (ms per 10 min) from which a "reaction slows down" hint is shown.</summary>
    public double FatigueRtTrendMsPer10Min { get; init; } = 30d;
}

/// <summary>One actionable hint in Polish from the advanced analysis (same shape as the training insights).</summary>
internal sealed record AnalysisInsight(string Id, string Area, string Title, string Detail, string Severity = "info");

/// <summary>Backlog 1/2/3/5 in one block of the features document; each part is null when its inputs are missing.</summary>
internal sealed record AdvancedAnalysis(
    string SchemaVersion,
    SprayAnalysis? Spray,
    CrosshairPlacementAnalysis? CrosshairPlacement,
    FlickTendencyAnalysis? FlickTendency,
    RoundContextAnalysis? RoundContext,
    IReadOnlyList<AnalysisInsight> Insights,
    /// <summary>Backlog 4: reaction, accuracy, counter-strafe and placement across halves, overtime and after long rounds.</summary>
    FatigueAnalysis? Fatigue = null);

internal static class AdvancedAnalysisCalculator
{
    public const string SchemaVersion = "analysis-v2";

    public static AdvancedAnalysis Compute(
        MatchInputs inputs,
        FeatureConfig config,
        bool syncOk,
        FovOnsetResult? fov,
        OvershootFeatures? overshoot,
        EconomyFeatures? economy,
        ReactionTimeResult? reactionTime = null,
        CombatFeatureSet? combat = null)
    {
        var a = config.Analysis;
        SprayAnalysis? spray = null;
        if (syncOk && inputs.Cvars is not null)
        {
            spray = SprayAnalyzer.Compute(inputs, a, RecoilPatternLibrary.LoadOrDefault(a.RecoilPatternsPath));
        }

        var placement = fov is null
            ? null
            : CrosshairPlacementAnalyzer.Compute(inputs, CombatFeatures.EngagementOpenings(fov.Onsets, inputs, config.Rt), a);
        var flick = overshoot is null
            ? null
            : FlickTendencyAnalyzer.Compute(overshoot.Flicks, inputs.Cvars, AnalysisMath.DpiFromMetadata(inputs.MouseMetadataJson), a);
        var openings = fov is null ? null : CombatFeatures.EngagementOpenings(fov.Onsets, inputs, config.Rt);
        var context = RoundContextAnalyzer.Compute(inputs, economy, openings, a);
        var fatigue = FatigueAnalyzer.Compute(inputs, a, reactionTime, combat, openings, config.CounterStrafe);

        var insights = new List<AnalysisInsight>();
        insights.AddRange(spray?.Insights ?? Array.Empty<AnalysisInsight>());
        insights.AddRange(placement?.Insights ?? Array.Empty<AnalysisInsight>());
        insights.AddRange(flick?.Insights ?? Array.Empty<AnalysisInsight>());
        insights.AddRange(context?.Insights ?? Array.Empty<AnalysisInsight>());
        insights.AddRange(fatigue?.Insights ?? Array.Empty<AnalysisInsight>());
        return new AdvancedAnalysis(SchemaVersion, spray, placement, flick, context, insights, fatigue);
    }
}

internal static class AnalysisMath
{
    public const double CmPerInch = 2.54d;

    internal static double? Median(IEnumerable<double> values) => PsychomotorFeatures.Median(values.ToList());

    internal static double? Quantile(IEnumerable<double> values, double p) =>
        FovOnsetDetector.Quantile(values.OrderBy(v => v).ToList(), p);

    internal static double? R(double? v, int digits) => v is null ? null : Math.Round(v.Value, digits);

    internal static double? Share(int part, int total) => total == 0 ? null : Math.Round(part / (double)total, 4);

    internal static string Pct(double? v) => v is null ? "—" : $"{v.Value * 100:0}%";

    internal static string? NormalizeWeapon(string? w) =>
        string.IsNullOrWhiteSpace(w) ? null : w.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase) ? w.ToLowerInvariant() : "weapon_" + w.ToLowerInvariant();

    /// <summary>Mouse DPI written by the logger (settings → metadata <c>Dpi</c>); null when the user never entered it.</summary>
    internal static int? DpiFromMetadata(string? metadataJson)
    {
        if (string.IsNullOrWhiteSpace(metadataJson))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(metadataJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("Dpi", out var dpi) &&
                dpi.ValueKind == JsonValueKind.Number &&
                dpi.TryGetInt32(out var value) && value > 0)
            {
                return value;
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }
}
