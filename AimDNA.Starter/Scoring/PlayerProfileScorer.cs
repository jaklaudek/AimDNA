using System.Text.Json.Serialization;

namespace AimDNA.Starter;

/// <summary>
/// Milestone C: rule-based 0–100 scores on five dimensions from a <see cref="MatchFeaturesReport"/>.
/// Every dimension is a weighted mean of components; a component is a raw feature mapped linearly between a "poor"
/// anchor (0 points) and an "excellent" anchor (100 points). Components whose input is missing are left out and the
/// remaining weights renormalise, so Σ contribution = dimension score. Weights and anchors live in
/// <see cref="ProfileScoringConfig"/> (part of <see cref="FeatureConfig"/>); the per-component breakdown is part of the JSON.
/// </summary>
internal static class PlayerProfileScorer
{
    public const string ProfileSchemaVersion = "profile-v3";

    public const string PsychomotorKey = "Psychomotor";
    public const string TacticalKey = "Tactical";
    public const string CombatKey = "Combat";
    public const string StressTiltKey = "StressTilt";
    public const string StrategicKey = "Strategic";

    private const int MinStillWindowsForScoped = 20;
    private const int MinShotsForRatio = 10;
    private const int MinKillsForTtk = 3;
    private const int MinStressWindows = 10;

    public static MatchPlayerProfile Score(MatchFeaturesReport report, FeatureConfig config)
    {
        var cfg = config.Profile;
        var psychomotor = Build(PsychomotorKey, "Psychomotoryka", PsychomotorInputs(report, cfg.Psychomotor));
        var tactical = Build(TacticalKey, "Taktyka", TacticalInputs(report, cfg.Tactical));
        var combat = Build(CombatKey, "Walka", CombatInputs(report, cfg.Combat));
        var stressTilt = Build(StressTiltKey, "Stres / tilt", StressTiltInputs(report, cfg.StressTilt));
        var strategic = Build(StrategicKey, "Strategia", StrategicInputs(report, cfg.Strategic));

        var dimensions = new ProfileDimensions(
            psychomotor.Score,
            tactical.Score,
            combat.Score,
            stressTilt.Score,
            strategic.Score);

        var overall = Round(
            WeightedMean(
                dimensions.Psychomotor,
                dimensions.Tactical,
                dimensions.Combat,
                dimensions.StressTilt,
                dimensions.Strategic,
                cfg.DimensionWeights));

        var breakdown = new[] { psychomotor, tactical, combat, stressTilt, strategic };
        var archetypes = PlayerArchetypes.Assess(dimensions, breakdown, report, report.Role);

        return new MatchPlayerProfile(
            ProfileSchemaVersion,
            cfg.SchemaVersion,
            dimensions,
            Round(100d - dimensions.StressTilt),
            overall,
            archetypes.PrimaryName,
            breakdown,
            "Rule-based profile from Milestone B features; no ML. Component score = linear map raw → 0–100 between the poor and " +
            "excellent anchors; contribution = score × effective weight (Σ contributions = dimension score). Components with " +
            "missing input are omitted and the other weights renormalised. Archetypes: weighted threshold rules over the dimensions " +
            "and demo role metrics (see Archetypes.Primary.Rules).",
            archetypes);
    }

    private static ProfileDimensionBreakdown Build(string dimension, string label, IReadOnlyList<ComponentInput> inputs)
    {
        var usable = inputs.Where(i => i.Raw.HasValue && !double.IsNaN(i.Raw.Value) && i.Config.Weight > 0).ToList();
        var weightSum = usable.Sum(i => i.Config.Weight);
        var components = new List<ProfileComponentScore>();
        var score = 0d;
        foreach (var input in inputs)
        {
            var isUsable = usable.Contains(input) && weightSum > 0;
            var normalized = isUsable ? Interpolate(input.Raw!.Value, input.Config.Poor, input.Config.Excellent) : (double?)null;
            var effective = isUsable ? input.Config.Weight / weightSum : 0d;
            var contribution = normalized.HasValue ? normalized.Value * effective : 0d;
            score += contribution;
            components.Add(new ProfileComponentScore(
                dimension,
                input.Metric,
                input.Raw,
                normalized.HasValue ? Math.Round(normalized.Value, 1) : null,
                input.Config.Weight,
                input.Label,
                input.Unit,
                input.Config.Excellent < input.Config.Poor ? "lower_is_better" : "higher_is_better",
                input.Config.Poor,
                input.Config.Excellent,
                input.Source,
                !isUsable,
                Math.Round(effective, 4),
                Math.Round(contribution, 2)));
        }

        var missing = components.Count(c => c.Missing);
        return new ProfileDimensionBreakdown(
            dimension,
            label,
            usable.Count == 0 || weightSum <= 0 ? 50d : Round(score),
            components.Count - missing,
            missing,
            components);
    }

    private static IReadOnlyList<ComponentInput> PsychomotorInputs(MatchFeaturesReport r, PsychomotorScoringConfig c)
    {
        var jitter = r.Jitter;
        return new[]
        {
            new ComponentInput("ReactionTime.MedianAcceptedMs", "Czas reakcji (mediana)", "ms",
                r.ReactionTime?.MedianAcceptedReactionTimeMs, c.ReactionTime,
                "Prosty RT wzrokowy ≈ 250 ms (literatura psychofizyczna); 600 ms = górny zakres zaakceptowanych RT (odrzucenie > 1000 ms). Premier: 337 ms."),
            new ComponentInput("Jitter.CalmMedianDetrendedRmsDeg", "Drżenie ręki w spokoju (RMS)", "°",
                jitter?.CalmMedianDetrendedRmsDeg, c.CalmRms,
                "Okna 100 ms bez ruchu celowania; Premier 0.067°, boty v4 0.064°. Zakres 0.05–0.20° = heurystyka (rząd 1–4 counts przy 2.2 × 0.022)."),
            new ComponentInput("Overshoot.MicroCorrectionRate", "Udział mikrokorekt po flicku", "udział",
                r.Overshoot?.MicroCorrectionRate, c.MicroCorrection,
                "Mikrokorekta ≤ 30 ms po flicku; Premier 17 %, boty v4 18 %. Zakres 8–35 % = heurystyka (rozstęp v3/v4/Premier)."),
            new ComponentInput("Jitter.ScopedMedianDetrendedRmsDeg", "Drżenie przy lunecie (RMS, stopnie widoku)", "°",
                jitter is { ScopedStillWindows: >= MinStillWindowsForScoped } ? jitter.ScopedMedianDetrendedRmsDeg : null,
                c.ScopedRms,
                "Okna ≥ 20 w lunecie, czułość lunety uwzględniona (zoom_sensitivity_ratio × FOV/90). Premier 0.033°. Zakres 0.02–0.12° = heurystyka.")
        };
    }

    private static IReadOnlyList<ComponentInput> TacticalInputs(MatchFeaturesReport r, TacticalScoringConfig c)
    {
        var cs = r.Combat?.CounterStrafe;
        var leetify = cs?.LeetifyStyle;
        var placement = r.Combat?.CrosshairPlacement;
        return new[]
        {
            new ComponentInput("Combat.CrosshairPlacement.ShareWithin5Deg", "Celownik ≤ 5° od głowy przy onsecie", "udział",
                placement?.ShareWithin5Deg, c.CrosshairShare,
                "Pozycja celownika przy pierwszym widoku wroga; Premier 64 %, boty v4 73 %. Zakres 25–85 % = heurystyka."),
            new ComponentInput("Combat.CrosshairPlacement.MeanAngleDeg", "Średni kąt celownika od głowy (pre-aim)", "°",
                placement?.MeanAngleDeg, c.PreaimMeanAngle,
                "Odpowiednik Leetify `preaim` (Premier: Leetify 8.41°, my 7.61°). Zakres 4–15° = heurystyka zakotwiczona na tych dwóch pomiarach."),
            new ComponentInput("Combat.CounterStrafe.LeetifyStyle.GoodRatio", "Counter-strafe (dobre strzały)", "udział",
                leetify is { EligibleShots: >= MinShotsForRatio } ? leetify.GoodRatio : null, c.CounterStrafeGood,
                "Pierwszy strzał po biegu, prędkość ≤ 0.6 × max broni. Premier: Leetify 61.5 % (24/39), my 62.5 % (25/40). Zakres 30–85 % = heurystyka."),
            new ComponentInput("Combat.CounterStrafe.LeetifyStyle.AccurateRatio", "Counter-strafe celny (≤ 0.34 × max)", "udział",
                leetify is { EligibleShots: >= MinShotsForRatio } ? leetify.AccurateRatio : null, c.CounterStrafeAccurate,
                "Próg 0.34 × max prędkości ≈ limit celności CS2 (odpowiada ≈ 34 % prędkości biegu). Premier 27.5 %. Zakres 10–60 % = heurystyka."),
            new ComponentInput("Combat.CounterStrafe.CounterStrafeRate", "Counter-strafe ścisły (≤ 5 u/s)", "udział",
                cs is { FirstShotsAfterMoving: >= MinShotsForRatio } ? cs.CounterStrafeRate : null, c.CounterStrafeStrict,
                "Pierwszy strzał po > 100 u/s zatrzymany do ≤ 5 u/s w 4 tickach; Premier 6.7 %. Zakres 2–28 % = heurystyka (v3/v4/Premier).")
        };
    }

    private static IReadOnlyList<ComponentInput> CombatInputs(MatchFeaturesReport r, CombatScoringConfig c)
    {
        var overall = r.Combat?.Overall;
        var rounds = r.Economy is { RoundsWithEconomy: > 0 } eco ? eco.RoundsWithEconomy
            : r.Combat is { ByRound.Count: > 0 } combat ? combat.ByRound.Count
            : 0;
        double? adr = overall is not null && rounds > 0 ? overall.Damage / (double)rounds : null;
        double? killsPerShot = overall is { Shots: > 0 } ? overall.Kills / (double)overall.Shots : null;
        var ttk = r.Combat?.Ttk;
        return new[]
        {
            new ComponentInput("Combat.Overall.Accuracy", "Celność", "udział",
                overall is { Shots: >= MinShotsForRatio } ? overall.Accuracy : null, c.Accuracy,
                "Trafienia / strzały. Premier: Leetify 23.6 %, my 24.1 %. Zakres 10–35 % = heurystyka (typowy Premier ~ 20–25 %)."),
            new ComponentInput("Combat.Overall.HeadshotHitShare", "Udział headshotów w trafieniach", "udział",
                overall is { Hits: >= MinShotsForRatio } ? overall.HeadshotHitShare : null, c.HeadshotShare,
                "Premier: Leetify `accuracy_head` 10.2 %, my 9.8 %. Zakres 5–30 % = heurystyka."),
            new ComponentInput("Combat.AdrFromDamage", "ADR (obrażenia / runda)", "HP",
                adr, c.Adr,
                "Premier: Leetify DPR 75.9, my 80.3 (inna definicja obrażeń, ~6 %). Zakres 50–100 = przyjęta skala ADR w CS2."),
            new ComponentInput("Combat.KillsPerShot", "Zabójstwa na strzał", "kill/strzał",
                killsPerShot, c.KillsPerShot,
                "Premier 16/212 = 7.5 %. Zakres 3–12 % = heurystyka."),
            new ComponentInput("Combat.Ttk.MedianTtkMs", "TTK (mediana, onset → kill)", "ms",
                ttk is { KillsWithOnset: >= MinKillsForTtk } ? ttk.MedianTtkMs : null, c.Ttk,
                "Premier 523 ms (12 killi z onsetem), boty v4 1234 ms. Zakres 450–1500 ms = heurystyka.")
        };
    }

    private static IReadOnlyList<ComponentInput> StressTiltInputs(MatchFeaturesReport r, StressTiltScoringConfig c)
    {
        var j = r.Jitter;
        var stressWindows = j?.StressWindows >= MinStressWindows;
        double? speedRatio = stressWindows && j!.StressMedianPathSpeedDegPerSecond.HasValue && j.CalmMedianPathSpeedDegPerSecond is > 0
            ? j.StressMedianPathSpeedDegPerSecond / j.CalmMedianPathSpeedDegPerSecond
            : null;
        var rt = r.ReactionTime;
        double? anticipation = rt is { EngagementCount: > 0 } ? rt.AnticipationCount / (double)rt.EngagementCount : null;
        return new[]
        {
            new ComponentInput("Jitter.StressToCalmRmsRatio", "Drżenie: stres / spokój (RMS)", "×",
                stressWindows ? j!.StressToCalmRmsRatio : null, c.StressRatio,
                "Okna ≤ 2 s po obrażeniach / flashu vs spokój; Premier 1.19× (108 okien stresu). Zakres 1.05–2.1× = heurystyka."),
            new ComponentInput("Jitter.StressCalmSpeedRatio", "Prędkość ścieżki: stres / spokój", "×",
                speedRatio, c.SpeedRatio,
                "Premier 1.03×. Zakres 1.0–1.35× = heurystyka."),
            new ComponentInput("ReactionTime.AnticipationShare", "Strzały przed widocznością wroga (impulsywność)", "udział zaangażowań",
                anticipation, c.Anticipation,
                "RT < 120 ms = strzał zanim wróg był widoczny (anticipation). Premier 6/28 = 21 %. Zakres 5–40 % = heurystyka.")
        };
    }

    private static IReadOnlyList<ComponentInput> StrategicInputs(MatchFeaturesReport r, StrategicScoringConfig c)
    {
        var economy = r.Economy;
        double? aligned = economy is { RoundsComparedWithTeam: > 0 }
            ? 1d - economy.MisalignedWithTeam / (double)economy.RoundsComparedWithTeam
            : null;
        double? forceShare = economy is { RoundsWithEconomy: > 0 } ? economy.ForceBuys / (double)economy.RoundsWithEconomy : null;
        var engagementApm = r.InputActivity?.Phases
            .FirstOrDefault(p => string.Equals(p.Phase, InputActivity.EngagementPhase, StringComparison.Ordinal))?.Apm;
        var liveApm = r.InputActivity?.Phases
            .FirstOrDefault(p => string.Equals(p.Phase, "round_live", StringComparison.Ordinal))?.Apm;
        double? apmRatio = engagementApm.HasValue && liveApm is > 0 ? engagementApm / liveApm : null;
        return new[]
        {
            new ComponentInput("Economy.TeamBuyAlignment", "Zgodność zakupu z drużyną", "udział rund",
                aligned, c.TeamAlignment,
                "Runda zgodna = ta sama klasa kupna co średnia żywych kolegów (próg semi-eco 2000). Premier 15/18 = 83 %. Zakres 50–100 % = heurystyka."),
            new ComponentInput("Economy.MeanEquipmentVsTeam", "Wyposażenie vs średnia drużyny", "$",
                economy?.MeanEquipmentVsTeam, c.EquipmentVsTeam,
                "Premier −353 $. Zakres −1800…+400 $ = heurystyka (dużo poniżej średniej = kupno poza ekonomią drużyny)."),
            new ComponentInput("Economy.ForceBuyShare", "Udział force buy w rundach", "udział rund",
                forceShare, c.ForceBuyShare,
                "Force = wydatek ≥ max(1000, 0.6 × gotówka) i końcowy sprzęt < 4000. Premier po doprecyzowaniu progów. Zakres 10–45 % = heurystyka (rzadziej = stabilniejsza ekonomia)."),
            new ComponentInput("InputActivity.EngagementToLiveApmRatio", "APM w walce / w rundzie", "×",
                apmRatio, c.EngagementApmRatio,
                "Premier 236 / 72 ≈ 3.3×. Zakres 1.4–3.8× = heurystyka (v4: 2.5×).")
        };
    }

    internal static double Interpolate(double value, double poor, double excellent)
    {
        if (poor == excellent)
        {
            return 50d;
        }

        return Math.Clamp(100d * (value - poor) / (excellent - poor), 0d, 100d);
    }

    internal static double ScoreLowerIsBetter(double? value, double excellent, double poor) =>
        value.HasValue && !double.IsNaN(value.Value) ? Interpolate(value.Value, poor, excellent) : 50d;

    internal static double ScoreHigherIsBetter(double? value, double low, double high) =>
        value.HasValue && !double.IsNaN(value.Value) ? Interpolate(value.Value, low, high) : 50d;

    private static double WeightedMean(
        double psychomotor,
        double tactical,
        double combat,
        double stressTilt,
        double strategic,
        ProfileDimensionWeights weights)
    {
        var sum = weights.Psychomotor + weights.Tactical + weights.Combat + weights.StressTilt + weights.Strategic;
        if (sum <= 0)
        {
            return 50d;
        }

        return (psychomotor * weights.Psychomotor +
                tactical * weights.Tactical +
                combat * weights.Combat +
                stressTilt * weights.StressTilt +
                strategic * weights.Strategic) / sum;
    }

    private static double Round(double value) => Math.Round(Math.Clamp(value, 0d, 100d), 1);

    private sealed record ComponentInput(
        string Metric,
        string Label,
        string Unit,
        double? Raw,
        ScoreComponentConfig Config,
        string Source);
}

internal sealed record MatchPlayerProfile(
    string SchemaVersion,
    string ConfigSchemaVersion,
    ProfileDimensions Dimensions,
    double TiltMeter,
    double Overall,
    string Archetype,
    IReadOnlyList<ProfileDimensionBreakdown> Breakdown,
    string Note,
    ArchetypeAssessment? Archetypes = null)
{
    [JsonIgnore]
    public IReadOnlyList<ProfileComponentScore> Components => Breakdown.SelectMany(b => b.Components).ToList();
}

internal sealed record ProfileDimensions(
    double Psychomotor,
    double Tactical,
    double Combat,
    double StressTilt,
    double Strategic);

/// <summary>One dimension: its score and the components it is made of (Σ <see cref="ProfileComponentScore.Contribution"/> = <see cref="Score"/>).</summary>
internal sealed record ProfileDimensionBreakdown(
    string Dimension,
    string Label,
    double Score,
    int ComponentsUsed,
    int ComponentsMissing,
    IReadOnlyList<ProfileComponentScore> Components);

/// <param name="RawValue">Feature value in <paramref name="Unit"/>; null = no data.</param>
/// <param name="NormalizedScore">0–100 component score; null when the component is missing.</param>
/// <param name="Weight">Configured weight.</param>
/// <param name="EffectiveWeight">Share of the dimension after dropping missing components (sums to 1).</param>
/// <param name="Contribution">Points added to the dimension score = <c>NormalizedScore × EffectiveWeight</c>.</param>
internal sealed record ProfileComponentScore(
    string Dimension,
    string Metric,
    double? RawValue,
    double? NormalizedScore,
    double Weight,
    string Label = "",
    string Unit = "",
    string Direction = "",
    double? PoorAnchor = null,
    double? ExcellentAnchor = null,
    string Source = "",
    bool Missing = false,
    double EffectiveWeight = 0d,
    double Contribution = 0d);

/// <summary>Weight and linear anchors of one component: score 0 at <see cref="Poor"/>, 100 at <see cref="Excellent"/> (either order).</summary>
internal sealed record ScoreComponentConfig
{
    public double Weight { get; init; }
    public double Poor { get; init; }
    public double Excellent { get; init; }

    public static ScoreComponentConfig Of(double weight, double poor, double excellent) =>
        new() { Weight = weight, Poor = poor, Excellent = excellent };
}

internal sealed record ProfileScoringConfig
{
    public const string CurrentSchemaVersion = "profile-scoring-v2";

    public string SchemaVersion { get; init; } = CurrentSchemaVersion;

    public ProfileDimensionWeights DimensionWeights { get; init; } = new();

    public PsychomotorScoringConfig Psychomotor { get; init; } = new();

    public TacticalScoringConfig Tactical { get; init; } = new();

    public CombatScoringConfig Combat { get; init; } = new();

    public StressTiltScoringConfig StressTilt { get; init; } = new();

    public StrategicScoringConfig Strategic { get; init; } = new();

    public void Validate(List<string> errors)
    {
        if (SchemaVersion != CurrentSchemaVersion)
        {
            errors.Add($"Profile.SchemaVersion must be {CurrentSchemaVersion}.");
        }

        var dim = DimensionWeights;
        if (dim.Psychomotor < 0 || dim.Tactical < 0 || dim.Combat < 0 || dim.StressTilt < 0 || dim.Strategic < 0 ||
            dim.Psychomotor + dim.Tactical + dim.Combat + dim.StressTilt + dim.Strategic <= 0)
        {
            errors.Add("Profile.DimensionWeights: all ≥ 0 and at least one > 0.");
        }

        foreach (var (name, component) in Components())
        {
            if (component.Weight < 0 || component.Poor == component.Excellent)
            {
                errors.Add($"Profile.{name}: Weight ≥ 0 and Poor ≠ Excellent.");
            }
        }
    }

    private IEnumerable<(string Name, ScoreComponentConfig Config)> Components() => new (string, ScoreComponentConfig)[]
    {
        ("Psychomotor.ReactionTime", Psychomotor.ReactionTime),
        ("Psychomotor.CalmRms", Psychomotor.CalmRms),
        ("Psychomotor.MicroCorrection", Psychomotor.MicroCorrection),
        ("Psychomotor.ScopedRms", Psychomotor.ScopedRms),
        ("Tactical.CrosshairShare", Tactical.CrosshairShare),
        ("Tactical.PreaimMeanAngle", Tactical.PreaimMeanAngle),
        ("Tactical.CounterStrafeGood", Tactical.CounterStrafeGood),
        ("Tactical.CounterStrafeAccurate", Tactical.CounterStrafeAccurate),
        ("Tactical.CounterStrafeStrict", Tactical.CounterStrafeStrict),
        ("Combat.Accuracy", Combat.Accuracy),
        ("Combat.HeadshotShare", Combat.HeadshotShare),
        ("Combat.Adr", Combat.Adr),
        ("Combat.KillsPerShot", Combat.KillsPerShot),
        ("Combat.Ttk", Combat.Ttk),
        ("StressTilt.StressRatio", StressTilt.StressRatio),
        ("StressTilt.SpeedRatio", StressTilt.SpeedRatio),
        ("StressTilt.Anticipation", StressTilt.Anticipation),
        ("Strategic.TeamAlignment", Strategic.TeamAlignment),
        ("Strategic.EquipmentVsTeam", Strategic.EquipmentVsTeam),
        ("Strategic.ForceBuyShare", Strategic.ForceBuyShare),
        ("Strategic.EngagementApmRatio", Strategic.EngagementApmRatio)
    };
}

internal sealed record ProfileDimensionWeights
{
    public double Psychomotor { get; init; } = 1d;
    public double Tactical { get; init; } = 1d;
    public double Combat { get; init; } = 1d;
    public double StressTilt { get; init; } = 1d;
    public double Strategic { get; init; } = 1d;
}

internal sealed record PsychomotorScoringConfig
{
    public ScoreComponentConfig ReactionTime { get; init; } = ScoreComponentConfig.Of(0.30d, 600d, 250d);
    public ScoreComponentConfig CalmRms { get; init; } = ScoreComponentConfig.Of(0.30d, 0.20d, 0.05d);
    public ScoreComponentConfig MicroCorrection { get; init; } = ScoreComponentConfig.Of(0.25d, 0.35d, 0.08d);
    public ScoreComponentConfig ScopedRms { get; init; } = ScoreComponentConfig.Of(0.15d, 0.12d, 0.02d);
}

internal sealed record TacticalScoringConfig
{
    public ScoreComponentConfig CrosshairShare { get; init; } = ScoreComponentConfig.Of(0.30d, 0.25d, 0.85d);
    public ScoreComponentConfig PreaimMeanAngle { get; init; } = ScoreComponentConfig.Of(0.20d, 15d, 4d);
    public ScoreComponentConfig CounterStrafeGood { get; init; } = ScoreComponentConfig.Of(0.25d, 0.30d, 0.85d);
    public ScoreComponentConfig CounterStrafeAccurate { get; init; } = ScoreComponentConfig.Of(0.15d, 0.10d, 0.60d);
    public ScoreComponentConfig CounterStrafeStrict { get; init; } = ScoreComponentConfig.Of(0.10d, 0.02d, 0.28d);
}

internal sealed record CombatScoringConfig
{
    public ScoreComponentConfig Accuracy { get; init; } = ScoreComponentConfig.Of(0.25d, 0.10d, 0.35d);
    public ScoreComponentConfig HeadshotShare { get; init; } = ScoreComponentConfig.Of(0.15d, 0.05d, 0.30d);
    public ScoreComponentConfig Adr { get; init; } = ScoreComponentConfig.Of(0.25d, 50d, 100d);
    public ScoreComponentConfig KillsPerShot { get; init; } = ScoreComponentConfig.Of(0.15d, 0.03d, 0.12d);
    public ScoreComponentConfig Ttk { get; init; } = ScoreComponentConfig.Of(0.20d, 1500d, 450d);
}

internal sealed record StressTiltScoringConfig
{
    public ScoreComponentConfig StressRatio { get; init; } = ScoreComponentConfig.Of(0.40d, 2.1d, 1.05d);
    public ScoreComponentConfig SpeedRatio { get; init; } = ScoreComponentConfig.Of(0.30d, 1.35d, 1.0d);
    public ScoreComponentConfig Anticipation { get; init; } = ScoreComponentConfig.Of(0.30d, 0.40d, 0.05d);
}

internal sealed record StrategicScoringConfig
{
    public ScoreComponentConfig TeamAlignment { get; init; } = ScoreComponentConfig.Of(0.35d, 0.50d, 1.0d);
    public ScoreComponentConfig EquipmentVsTeam { get; init; } = ScoreComponentConfig.Of(0.20d, -1800d, 400d);
    public ScoreComponentConfig ForceBuyShare { get; init; } = ScoreComponentConfig.Of(0.20d, 0.45d, 0.10d);
    public ScoreComponentConfig EngagementApmRatio { get; init; } = ScoreComponentConfig.Of(0.25d, 1.4d, 3.8d);
}
