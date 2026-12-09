namespace AimDNA.Starter.Web;

internal sealed record FeatureSessionSummaryDto(
    string Id,
    string FileName,
    string? MapName,
    string? LocalPlayerName,
    bool SyncPassed,
    bool ExcludedFromRt,
    string SchemaVersion,
    DateTimeOffset? EndedUtc = null,
    string? Result = null,
    int? ScoreLocal = null,
    int? ScoreEnemy = null,
    double? Overall = null,
    string? SyncStatus = null,
    string? Archetype = null,
    string? Mode = null);

internal sealed record ProfileRadarDto(
    IReadOnlyList<RadarAxisDto> Axes,
    double Overall,
    double TiltMeter,
    string Archetype,
    string Note,
    bool FromMilestoneC,
    ArchetypeAssessmentJson? Archetypes = null);

internal sealed record RadarAxisDto(
    string Label,
    double Value,
    string SourceMetric,
    string ShortLabel = "",
    IReadOnlyList<ProfileComponentDto>? Components = null);

/// <summary>One component of a dimension: raw value, 0–100 score, effective weight and contribution in points.</summary>
internal sealed record ProfileComponentDto(
    string Metric,
    string Label,
    string Unit,
    double? Raw,
    double? Score,
    double Weight,
    double EffectiveWeight,
    double Contribution,
    bool Missing,
    string Direction,
    double? Poor,
    double? Excellent,
    string Source);

internal sealed record SyncReportViewDto(
    bool SyncPassed,
    bool ExcludedFromRt,
    int MatchedPairCount,
    double MedianAbsResidualMs,
    double P95AbsResidualMs,
    double DriftMsPerMatch,
    int MinMatchedPairsRequired,
    double MedianAbsResidualMaxMs,
    double P95AbsResidualMaxMs,
    double DriftMaxMsPerMatch,
    string? CalibrationWeapon,
    double? OffsetRefinementMs,
    string? FailureReason,
    IReadOnlyList<SyncGateRowDto> Gates);

internal sealed record SyncGateRowDto(string Name, double Actual, double Limit, bool Passed, string Unit);

/// <summary>Resolved, ready-to-render crosshair settings (preset color already turned into one RGB).</summary>
internal sealed record CrosshairViewDto(
    int Style, double Size, double Thickness, double Gap, int ColorR, int ColorG, int ColorB,
    double Alpha, bool UseAlpha, bool Dot, bool TStyle, double OutlineThickness, string CommandBlock);

internal sealed record ProCrosshairPresetDto(
    string Player, string Team, CrosshairViewDto Crosshair);

internal sealed class Cs2FeaturesDocument
{
    public string? SchemaVersion { get; set; }
    public string? MapName { get; set; }
    public string? LocalPlayerName { get; set; }
    public ulong? LocalPlayerSteamId { get; set; }
    public bool SyncPassed { get; set; }
    public bool ExcludedFromRt { get; set; }
    public string? DemoJsonPath { get; set; }
    public SyncReportJson? SyncReport { get; set; }
    public ReactionTimeBlockJson? ReactionTime { get; set; }
    public CombatRootJson? Combat { get; set; }
    public JitterJson? Jitter { get; set; }
    public ProfileBlockJson? Profile { get; set; }
    public RoleBlockJson? Role { get; set; }
    public HltvRatingJson? HltvRating { get; set; }
    public List<TrainingInsightJson>? TrainingRecommendations { get; set; }
    public CvarsBlockJson? Cvars { get; set; }
    /// <summary>Advanced analysis block (only the fatigue part is read by the panel so far).</summary>
    public AnalysisRootJson? Analysis { get; set; }
}

internal sealed class CvarsBlockJson
{
    public double Sensitivity { get; set; }
    public double MYaw { get; set; }
    public double MPitch { get; set; }
    public double ZoomSensitivityRatio { get; set; }
    public CrosshairCvarsJson? Crosshair { get; set; }
}

/// <summary>Raw <c>cl_crosshair*</c> cvars read from the local player's own CS2 config (never networked
/// in the demo, so this only ever describes the machine the mouse logger ran on).</summary>
internal sealed class CrosshairCvarsJson
{
    public int Style { get; set; }
    public double Size { get; set; }
    public double Thickness { get; set; }
    public double Gap { get; set; }
    public bool GapUsesWeaponValue { get; set; }
    public int ColorIndex { get; set; }
    public int ColorR { get; set; }
    public int ColorG { get; set; }
    public int ColorB { get; set; }
    public double Alpha { get; set; }
    public bool UseAlpha { get; set; }
    public bool Dot { get; set; }
    public bool TStyle { get; set; }
    public double OutlineThickness { get; set; }
}

internal sealed class RoleBlockJson
{
    public int Rounds { get; set; }
    public int Kills { get; set; }
    public int Deaths { get; set; }
    public int Assists { get; set; }
    public double KillsPerRound { get; set; }
    public double DeathsPerRound { get; set; }
    public double? KastRate { get; set; }
    public double SurvivalRate { get; set; }
    public RoleOpeningJson? Opening { get; set; }
    public RoleClutchJson? Clutch { get; set; }
    public RoleUtilityJson? Utility { get; set; }
}

internal sealed class RoleOpeningJson
{
    public int OpeningKills { get; set; }
    public int OpeningDeaths { get; set; }
    public int Attempts { get; set; }
    public double AttemptRate { get; set; }
    public double? SuccessRate { get; set; }
}

internal sealed class RoleClutchJson
{
    public int Situations { get; set; }
    public int Wins { get; set; }
    public double? WinRate { get; set; }
    public int ClutchKills { get; set; }
}

internal sealed class RoleUtilityJson
{
    public double GrenadesPerRound { get; set; }
}

internal sealed class HltvRatingJson
{
    public double KastPercent { get; set; }
    public double KillsPerRound { get; set; }
    public double DeathsPerRound { get; set; }
    public double AssistsPerRound { get; set; }
    public double Adr { get; set; }
    public double FloppyImpact { get; set; }
    public double SituationalImpact { get; set; }
    public double Rating20 { get; set; }
    public int OpeningKills { get; set; }
    public int OpeningDeaths { get; set; }
    public int ClutchWins { get; set; }
    public int ClutchKills { get; set; }
    public int Rounds { get; set; }
    public string? Definition { get; set; }
}

internal sealed class TrainingInsightJson
{
    public string? Id { get; set; }
    public string? Area { get; set; }
    public string? Title { get; set; }
    public string? Detail { get; set; }
    public string? Severity { get; set; }
}

internal sealed class ProfileBlockJson
{
    public string? SchemaVersion { get; set; }
    public ProfileDimensionsJson? Dimensions { get; set; }
    public double TiltMeter { get; set; }
    public double Overall { get; set; }
    public string? Archetype { get; set; }
    public string? Note { get; set; }
    public List<ProfileDimensionBreakdownJson>? Breakdown { get; set; }
    public ArchetypeAssessmentJson? Archetypes { get; set; }
}

internal sealed class ArchetypeAssessmentJson
{
    public string? Version { get; set; }
    public ArchetypeMatchJson? Primary { get; set; }
    public ArchetypeMatchJson? Secondary { get; set; }
    public List<ArchetypeMatchJson>? Candidates { get; set; }
    public int RoundsAnalysed { get; set; }
    public List<string>? Notes { get; set; }
}

internal sealed class ArchetypeMatchJson
{
    public string? Id { get; set; }
    public string? Name { get; set; }
    public string? Description { get; set; }
    public double Score { get; set; }
    public double Coverage { get; set; }
    public double Confidence { get; set; }
    public string? ConfidenceLabel { get; set; }
    public bool Eligible { get; set; }
    public List<ArchetypeRuleJson>? Rules { get; set; }
    public string? Summary { get; set; }
}

internal sealed class ArchetypeRuleJson
{
    public string? Id { get; set; }
    public string? Label { get; set; }
    public string? Metric { get; set; }
    public string? MetricLabel { get; set; }
    public string? Comparison { get; set; }
    public double Threshold { get; set; }
    public double? Value { get; set; }
    public string? Unit { get; set; }
    public bool? Passed { get; set; }
    public double Weight { get; set; }
    public bool Required { get; set; }
    public bool Available { get; set; }
    public string? Rationale { get; set; }
}

internal sealed class ProfileDimensionBreakdownJson
{
    public string? Dimension { get; set; }
    public string? Label { get; set; }
    public double Score { get; set; }
    public int ComponentsUsed { get; set; }
    public int ComponentsMissing { get; set; }
    public List<ProfileComponentJson>? Components { get; set; }
}

internal sealed class ProfileComponentJson
{
    public string? Metric { get; set; }
    public string? Label { get; set; }
    public string? Unit { get; set; }
    public double? RawValue { get; set; }
    public double? NormalizedScore { get; set; }
    public double Weight { get; set; }
    public double EffectiveWeight { get; set; }
    public double Contribution { get; set; }
    public bool Missing { get; set; }
    public string? Direction { get; set; }
    public double? PoorAnchor { get; set; }
    public double? ExcellentAnchor { get; set; }
    public string? Source { get; set; }
}

internal sealed class ProfileDimensionsJson
{
    public double Psychomotor { get; set; }
    public double Tactical { get; set; }
    public double Combat { get; set; }
    public double StressTilt { get; set; }
    public double Strategic { get; set; }
}

internal sealed class SyncReportJson
{
    public bool SyncPassed { get; set; }
    public bool ExcludedFromRt { get; set; }
    public int MatchedPairCount { get; set; }
    public double MedianAbsResidualMs { get; set; }
    public double P95AbsResidualMs { get; set; }
    public double DriftMsPerMatch { get; set; }
    public int MinMatchedPairsRequired { get; set; }
    public double MedianAbsResidualMaxMs { get; set; }
    public double P95AbsResidualMaxMs { get; set; }
    public double DriftMaxMsPerMatch { get; set; }
    public string? FailureReason { get; set; }
    public string? CalibrationWeapon { get; set; }
    public double? OffsetRefinementMs { get; set; }
}

internal sealed class ReactionTimeBlockJson
{
    public List<RtSampleJson>? Samples { get; set; }
    public double? MedianAcceptedReactionTimeMs { get; set; }
    public int? AcceptedCount { get; set; }
    public int? EngagementCount { get; set; }
    public int? AnticipationCount { get; set; }
    public int? ScopedAcceptedCount { get; set; }
    public double? MedianAcceptedScopedMs { get; set; }
    public double? MedianAcceptedUnscopedMs { get; set; }
}

internal sealed class RtSampleJson
{
    public int SpottedOnsetTick { get; set; }
    public double? ReactionTimeMs { get; set; }
    public string? Disposition { get; set; }
    public int? EngagementId { get; set; }
    public ulong? EnemySteamId { get; set; }
}

internal sealed class CombatRootJson
{
    public CombatBucketJson? Overall { get; set; }
    public List<CombatBucketJson>? ByWeapon { get; set; }
    public CombatTtkJson? Ttk { get; set; }
    public CounterStrafeJson? CounterStrafe { get; set; }
    public CrosshairPlacementJson? CrosshairPlacement { get; set; }
}

internal sealed class CombatBucketJson
{
    public string? Key { get; set; }
    public double? Accuracy { get; set; }
    public int? Shots { get; set; }
    public int? Hits { get; set; }
    public int? HeadshotHits { get; set; }
    public int? Kills { get; set; }
    public int? Damage { get; set; }
    public double? HeadshotHitShare { get; set; }
}

internal sealed class CombatTtkJson
{
    public int Kills { get; set; }
    public int KillsWithOnset { get; set; }
    public double? MedianTtkMs { get; set; }
    public double? MeanTtkMs { get; set; }
    public List<CombatKillRecordJson>? KillList { get; set; }
}

internal sealed class CombatKillRecordJson
{
    public string? Weapon { get; set; }
    public double? TtkMs { get; set; }
    public bool Headshot { get; set; }
}

internal sealed class CounterStrafeJson
{
    public double? CounterStrafeRate { get; set; }
    public int FirstShotsAfterMoving { get; set; }
    public int CounterStrafes { get; set; }
    public CounterStrafeLeetifyJson? LeetifyStyle { get; set; }
}

internal sealed class CounterStrafeLeetifyJson
{
    public int EligibleShots { get; set; }
    public int GoodShots { get; set; }
    public double? GoodRatio { get; set; }
    public int AccurateShots { get; set; }
    public double? AccurateRatio { get; set; }
}

internal sealed class CrosshairPlacementJson
{
    public double? MedianAngleDeg { get; set; }
    public double? MedianOffsetDeg { get; set; }
    public double? ShareWithin5Deg { get; set; }
}

internal sealed class JitterJson
{
    public double StressToCalmRmsRatio { get; set; }
    public double CalmMedianDetrendedRmsDeg { get; set; }
    public int ScopedStillWindows { get; set; }
    public double? ScopedMedianDetrendedRmsDeg { get; set; }
    public int StressWindows { get; set; }
}

internal sealed class FusedDocumentJson
{
    public List<FusedPairJson>? Pairs { get; set; }
    public string? ParsedDemoJsonPath { get; set; }
}

internal sealed class FusedPairJson
{
    public int Tick { get; set; }
    public int RoundIndex { get; set; }
    public int TicksSinceRoundStart { get; set; }
    public string? Weapon { get; set; }
    public string? MatchStatus { get; set; }
    public double? ClickDeltaMs { get; set; }
}

internal sealed class ParsedDemoMinimalJson
{
    public string? MapName { get; set; }
    public double TickRate { get; set; } = 64;
    public int? GameType { get; set; }
    public int? GameMode { get; set; }
    public string? GameModeLabel { get; set; }
    public List<int>? RoundStartTicks { get; set; }
    public List<ParsedPlayerProfileJson>? BehavioralProfiles { get; set; }
    public List<ParsedPlayerJson>? Players { get; set; }
    public List<ParsedFireJson>? WeaponFireEvents { get; set; }
    public List<ParsedCombatJson>? CombatEvents { get; set; }
    public List<ParsedUtilityJson>? UtilityEvents { get; set; }
    public List<ParsedObjectiveJson>? ObjectiveEvents { get; set; }
    public List<ParsedGrenadeJson>? GrenadeEvents { get; set; }
    public List<ParsedEconomySnapshotJson>? EconomySnapshots { get; set; }
    public List<ParsedRoundEndJson>? RoundEndEvents { get; set; }
    public List<ParsedWeaponSkinUsageJson>? WeaponSkinUsages { get; set; }
}

internal sealed class ParsedPlayerJson
{
    public string? Name { get; set; }
    public ulong? SteamId { get; set; }
    public int? UserId { get; set; }
    public string? Team { get; set; }
}

internal sealed class ParsedFireJson
{
    public int Tick { get; set; }
    public ulong? SteamId { get; set; }
    public string? Weapon { get; set; }
    public double? X { get; set; }
    public double? Y { get; set; }
    public double? Z { get; set; }
    public int? PaintKit { get; set; }
    public int? PaintSeed { get; set; }
    public double? PaintWear { get; set; }
    public int? StatTrak { get; set; }
    public string? CustomName { get; set; }
}

internal sealed class ParsedCombatJson
{
    public string EventType { get; set; } = "";
    public int Tick { get; set; }
    public string? AttackerName { get; set; }
    public ulong? AttackerSteamId { get; set; }
    public string? VictimName { get; set; }
    public ulong? VictimSteamId { get; set; }
    public int? HitGroup { get; set; }
    public int? Damage { get; set; }
    public string? Weapon { get; set; }
    public bool? IsHeadshot { get; set; }
    public bool? IsWallbang { get; set; }
    public bool? IsNoScope { get; set; }
    public bool? IsThroughSmoke { get; set; }
    public bool? AttackerBlind { get; set; }
    public int? AttackerUserId { get; set; }
    public int? VictimUserId { get; set; }
    public double? AttackerX { get; set; }
    public double? AttackerY { get; set; }
    public double? AttackerZ { get; set; }
    public double? VictimX { get; set; }
    public double? VictimY { get; set; }
    public double? VictimZ { get; set; }
    public string? AssisterName { get; set; }
    public ulong? AssisterSteamId { get; set; }
    public int? AssisterUserId { get; set; }
    public bool? AssistedFlash { get; set; }
    public int? PaintKit { get; set; }
    public int? PaintSeed { get; set; }
    public double? PaintWear { get; set; }
    public int? StatTrak { get; set; }
    public string? CustomName { get; set; }
}

internal sealed class ParsedWeaponSkinUsageJson
{
    public ulong? SteamId { get; set; }
    public int? UserId { get; set; }
    public string? PlayerName { get; set; }
    public string Weapon { get; set; } = "";
    public int PaintKit { get; set; }
    public int Kills { get; set; }
    public int Fires { get; set; }
    public double? PaintWear { get; set; }
    public int? StatTrak { get; set; }
    public string? CustomName { get; set; }
}

internal sealed class ParsedUtilityJson
{
    public string EventType { get; set; } = "";
    public int Tick { get; set; }
    public string? ThrowerName { get; set; }
    public ulong? ThrowerSteamId { get; set; }
    public string? VictimName { get; set; }
    public ulong? VictimSteamId { get; set; }
    public double? EffectDurationSeconds { get; set; }
    public int? ThrowerUserId { get; set; }
    public int? VictimUserId { get; set; }
}

internal sealed class ParsedObjectiveJson
{
    public string EventType { get; set; } = "";
    public int Tick { get; set; }
    public string? PlayerName { get; set; }
    public ulong? PlayerSteamId { get; set; }
    public string? Site { get; set; }
}

internal sealed class ParsedGrenadeJson
{
    public string EventType { get; set; } = "";
    public int Tick { get; set; }
    public string? ThrowerName { get; set; }
    public ulong? ThrowerSteamId { get; set; }
    public string? GrenadeType { get; set; }
    public double? X { get; set; }
    public double? Y { get; set; }
    public double? Z { get; set; }
    public int? ThrowerUserId { get; set; }
    public long? ProjectileId { get; set; }
    public List<ParsedTrajectorySampleJson>? Trajectory { get; set; }
}

internal sealed class ParsedTrajectorySampleJson
{
    public int Tick { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
}

internal sealed class ParsedEconomySnapshotJson
{
    public int Tick { get; set; }
    public int RoundIndex { get; set; }
    public List<ParsedEconomyEntryJson>? PlayerEconomy { get; set; }
}

internal sealed class ParsedEconomyEntryJson
{
    public string? PlayerName { get; set; }
    public ulong SteamId { get; set; }
    public int UserId { get; set; }
    public string? Team { get; set; }
    public int Money { get; set; }
    public int EquipmentValue { get; set; }

    /// <summary>CS Rating (RankType 11 = Premier) albo ranga mapy (12 = Competitive); 0 w starszych demach.</summary>
    public int Rank { get; set; }
    public int RankType { get; set; }
    public int CompetitiveWins { get; set; }
}

internal sealed class ParsedRoundEndJson
{
    public int Tick { get; set; }
    public int RoundIndex { get; set; }
    public string? Winner { get; set; }

    /// <summary>demoinfocs RoundEndReason: 1 bomba, 7 rozbrojenie, 8/9 eliminacja, 12 czas; 0 = brak (stary JSON).</summary>
    public int Reason { get; set; }
}

internal sealed class ParsedPlayerProfileJson
{
    public string PlayerName { get; set; } = "";
    public string Team { get; set; } = "";
    public int Kills { get; set; }
    public int Deaths { get; set; }
    public double Adr { get; set; }
    public double HeadshotPercent { get; set; }
    public int HeGrenadeDamage { get; set; }
    public double EntryIndexPercent { get; set; }
}
