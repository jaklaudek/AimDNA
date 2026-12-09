using System.Text.Json;

namespace AimDNA.Starter;

/// <summary>
/// All feature thresholds in one versioned JSON document.
/// The display profile (FOV) is not part
/// of this config: it is per session (manifest / mouse log metadata).
/// </summary>
internal sealed record FeatureConfig
{
    public const string CurrentSchemaVersion = "features-config-v1";

    public string SchemaVersion { get; init; } = CurrentSchemaVersion;

    public RtConfig Rt { get; init; } = new();

    public EyeHeightConfig EyeHeight { get; init; } = new();

    /// <summary>Zoom FOV and scoped sensitivity of AWP / SSG 08 / auto-snipers (FOV-based RT, mouse-derived metrics).</summary>
    public ScopeConfig Scope { get; init; } = ScopeConfig.Default;

    public ViewValidationConfig ViewValidation { get; init; } = new();

    public JitterConfig Jitter { get; init; } = new();

    public OvershootConfig Overshoot { get; init; } = new();

    public CounterStrafeThresholds CounterStrafe { get; init; } = CounterStrafeThresholds.Default;

    public TtkConfig Ttk { get; init; } = new();

    public InputActivityConfig InputActivity { get; init; } = new();

    public EconomyConfig Economy { get; init; } = new();

    /// <summary>Spray, crosshair placement, flick tendency and round-context analysis (Features/Analysis).</summary>
    public AnalysisConfig Analysis { get; init; } = new();

    /// <summary>Milestone C: rule-based profile dimension weights and anchor thresholds.</summary>
    public ProfileScoringConfig Profile { get; init; } = new();

    public static FeatureConfig Default { get; } = new();

    public static FeatureConfig Load(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Default;
        }

        var config = JsonSerializer.Deserialize<FeatureConfig>(File.ReadAllText(path))
                     ?? throw new InvalidOperationException($"Empty feature config: {path}");
        config.Validate();
        return config;
    }

    public void Validate()
    {
        var errors = new List<string>();
        if (SchemaVersion != CurrentSchemaVersion)
        {
            errors.Add($"SchemaVersion must be {CurrentSchemaVersion}.");
        }

        if (Rt.AnticipationMs <= 0 || Rt.RejectMs <= Rt.AnticipationMs)
        {
            errors.Add("Rt: 0 < AnticipationMs < RejectMs.");
        }

        if (Rt.EngagementWindowMs <= 0 || Rt.RespotMergeMs < 0)
        {
            errors.Add("Rt: EngagementWindowMs > 0, RespotMergeMs ≥ 0.");
        }

        if (EyeHeight.StandingUnits <= EyeHeight.DuckingUnits || EyeHeight.DuckingUnits <= 0)
        {
            errors.Add("EyeHeight: 0 < DuckingUnits < StandingUnits.");
        }

        Scope.Validate(errors);

        if (Jitter.WindowMs < 10 || Jitter.MaxMeanSpeedDegPerSecond <= 0)
        {
            errors.Add("Jitter: WindowMs ≥ 10, MaxMeanSpeedDegPerSecond > 0.");
        }

        if (Overshoot.FlickMinPeakSpeedDegPerSecond <= 0 || Overshoot.CorrectionWindowMs <= 0 || Overshoot.MinReversalDeg <= 0)
        {
            errors.Add("Overshoot: speeds, window and reversal must be > 0.");
        }

        if (CounterStrafe.LookbackTicks < 1 || CounterStrafe.MaxSpeedUnitsPerSecond < 0)
        {
            errors.Add("CounterStrafe: LookbackTicks ≥ 1, MaxSpeedUnitsPerSecond ≥ 0.");
        }

        if (InputActivity.MaxFlightGapMs <= 0 || InputActivity.EngagementActivityMs <= 0)
        {
            errors.Add("InputActivity: MaxFlightGapMs > 0, EngagementActivityMs > 0.");
        }

        if (!(0 < Economy.EcoMaxEquipment && Economy.EcoMaxEquipment < Economy.SemiEcoMaxEquipment &&
              Economy.SemiEcoMaxEquipment < Economy.FullBuyMinEquipment) ||
            Economy.ForceSpendShare is <= 0 or > 1)
        {
            errors.Add("Economy: 0 < EcoMax < SemiEcoMax < FullBuyMin, 0 < ForceSpendShare ≤ 1.");
        }

        Profile.Validate(errors);

        if (errors.Count > 0)
        {
            throw new InvalidOperationException("Invalid feature config: " + string.Join(" ", errors));
        }
    }
}

internal sealed record RtConfig
{
    public double AnticipationMs { get; init; } = ReactionTimeCalculator.AnticipationThresholdMs;
    public double RejectMs { get; init; } = ReactionTimeCalculator.RejectThresholdMs;
    public double EngagementWindowMs { get; init; } = ReactionTimeCalculator.EngagementWindowMs;
    public double RespotMergeMs { get; init; } = ReactionTimeCalculator.RespotMergeMs;
}

/// <summary>Eye height above the player origin (CS2 view offset, Hammer units).</summary>
internal sealed record EyeHeightConfig
{
    public double StandingUnits { get; init; } = 64.09d;
    public double DuckingUnits { get; init; } = 46.04d;
}

/// <summary>B1 check: yaw change from mouse counts vs yaw change in the demo between frames.</summary>
internal sealed record ViewValidationConfig
{
    public double MinCorrelation { get; init; } = 0.95d;
    public double MaxMedianAbsErrorDeg { get; init; } = 0.5d;
    /// <summary>Lags (ms) scanned to report the mouse→demo alignment that maximises correlation.</summary>
    public double LagScanMaxMs { get; init; } = 100d;
    public double LagScanStepMs { get; init; } = 5d;
}

internal sealed record JitterConfig
{
    public double WindowMs { get; init; } = 100d;
    /// <summary>Windows with mean angular speed above this are aiming motion, not tremor.</summary>
    public double MaxMeanSpeedDegPerSecond { get; init; } = 20d;
    public int MinReportsPerWindow { get; init; } = 20;
    /// <summary>Window counts as "stress" when the player took damage this recently or is flashed.</summary>
    public double StressAfterDamageMs { get; init; } = 2000d;
}

internal sealed record OvershootConfig
{
    public double FlickMinPeakSpeedDegPerSecond { get; init; } = 150d;
    public double FlickMinDurationMs { get; init; } = 10d;
    /// <summary>Flick ends when speed falls below this fraction of its peak.</summary>
    public double FlickEndSpeedFraction { get; init; } = 0.2d;
    /// <summary>A reversal starting within this time after the flick end is a micro-correction (plan: ~20–30 ms).</summary>
    public double CorrectionWindowMs { get; init; } = 30d;
    public double MinReversalDeg { get; init; } = 0.1d;
    /// <summary>Reversal amplitude is integrated at most this long.</summary>
    public double MaxCorrectionDurationMs { get; init; } = 150d;
    /// <summary>Flick counts as aimed at an enemy when it ends within this angle of a visible enemy head.</summary>
    public double TargetMatchMaxDeg { get; init; } = 5d;
}

internal sealed record TtkConfig
{
    /// <summary>A kill is attributed to the victim's latest FOV onset at most this long before it.</summary>
    public double MaxOnsetToKillMs { get; init; } = 10000d;
}

internal sealed record InputActivityConfig
{
    /// <summary>Flight (release → next press) is only measured when the two presses are at most this far apart.</summary>
    public double MaxFlightGapMs { get; init; } = 1000d;
    /// <summary>"Engagement" activity phase = this long after each engagement-opening FOV onset.</summary>
    public double EngagementActivityMs { get; init; } = 3000d;
}

/// <summary>
/// Per-player buy classes by equipment value at freeze-time end (final 2026-12-04, see DECISIONS.md). Equipment value counts
/// every item held, including the default pistol (200), so the bands follow CS2 prices: eco &lt; 1000 (pistol + kevlar 650 at
/// most), semi-eco &lt; 2000 (SMG or upgraded pistol + armour), semi-buy / force &lt; 3900, full buy ≥ 3900 = the cheapest
/// tier-1 rifle loadout (AK-47 2700 + kevlar &amp; helmet 1000 + default pistol 200). Full-buy money 4000 = AK + helmet + one
/// smoke (common $4000 full-buy rule).
/// </summary>
internal sealed record EconomyConfig
{
    public int EcoMaxEquipment { get; init; } = 1000;
    public int SemiEcoMaxEquipment { get; init; } = 2000;
    public int FullBuyMinEquipment { get; init; } = 3900;
    /// <summary>Force buy: start money below this (no full buy affordable) and most of it spent.</summary>
    public int FullBuyMoney { get; init; } = 4000;
    /// <summary>Force buy spends ≥ this share of the start money (a deliberate all-in, not an armour top-up).</summary>
    public double ForceSpendShare { get; init; } = 0.6d;
    /// <summary>…and at least this much (kevlar + helmet), so armour-only rounds are never a force.</summary>
    public int ForceMinSpend { get; init; } = 1000;
    /// <summary>Save: spent at most this (kevlar + helmet = 1000 still counts) and equipment stays in the eco/semi-eco band.</summary>
    public int SaveMaxSpend { get; init; } = 1000;
    /// <summary>
    /// Live round indices that are pistol rounds; null (default) = round 1 and the first round of the 2nd half
    /// (MR12: 1 and 13; Wingman MR8: 1 and 9). Overtime halves start with $10 000 and have no pistol round.
    /// </summary>
    public IReadOnlyList<int>? PistolRounds { get; init; }

    public IReadOnlyCollection<int> PistolRoundsFor(string? gameModeLabel) =>
        PistolRounds is { } fixedRounds
            ? fixedRounds.ToHashSet()
            : AimDNA.Ingest.GameModeLabels.IsWingman(gameModeLabel) ? new HashSet<int> { 1, 9 } : new HashSet<int> { 1, 13 };
}
