namespace AimDNA.Starter.Web;

internal sealed record ReportSummaryDto(
    string Id,
    DateTimeOffset GeneratedAtUtc,
    string? MapName,
    string Archetype,
    double MatchCoveragePercent);

internal sealed record TimelinePointDto(
    float SecondInRound,
    int ApmValue,
    float JitterLevel,
    string? EventType,
    string? MatchStatus);

internal sealed record BehavioralProfilingReport(
    DateTimeOffset GeneratedAtUtc,
    BehavioralSourceInfo Source,
    SyncQuality Sync,
    BehavioralScoreCard Score,
    DemoAggregateStats? DemoAggregate,
    List<BehavioralTimeSeriesRow> TimeSeries);

internal sealed record BehavioralSourceInfo(
    string ParsedDemoJsonPath,
    string? FusedJsonPath,
    string? MapName,
    ulong? LocalPlayerSteamId,
    int TickRangeStart,
    int TickRangeEnd,
    int TickSpan);

internal sealed record SyncQuality(
    string Mode,
    int PairCount,
    int MatchedPairCount,
    int UnmatchedPairCount,
    double MatchCoveragePercent,
    double MedianAbsDeltaMs,
    double P90AbsDeltaMs,
    double P95AbsDeltaMs);

internal sealed record BehavioralScoreCard(
    double Mechanika,
    double Agresja,
    double Opanowanie,
    double Wspolpraca,
    string Archetyp);

internal sealed record DemoAggregateStats(
    int Kills,
    int Deaths,
    double Adr,
    double HeadshotPercent,
    int FlashCount,
    int BombPlants,
    int BombDefuses);

internal sealed record BehavioralTimeSeriesRow(
    int Tick,
    int RoundIndex,
    string? MatchStatus,
    string? Weapon,
    double? ClickDeltaMs,
    double ApmEstimate,
    double JitterProxy,
    double StressProxy,
    bool IsCombat,
    bool IsDamaged,
    int KeyboardTotalEvents,
    int KeyboardMovementEvents,
    int KeyboardUniqueKeys);

internal sealed record ParsedDemoDto(
    string? MapName,
    List<Cs2PlayerStateSampleDto>? PlayerStateSamples,
    List<Cs2BehavioralProfileDemoDto>? BehavioralProfiles);

internal sealed record Cs2PlayerStateSampleDto(
    int? Tick,
    string? PlayerName,
    ulong? SteamId,
    double? X,
    double? Y,
    double? Z,
    double? Pitch,
    double? Yaw,
    double? VelocityX,
    double? VelocityY,
    bool? IsDucking,
    bool? IsWalking);

internal sealed record Cs2BehavioralProfileDemoDto(
    ulong SteamId,
    string PlayerName,
    string Team,
    int Kills,
    int Deaths,
    int HeadshotKills,
    double HeadshotPercent,
    int DamageGiven,
    double Adr,
    int ShotsFired,
    int HitsGiven,
    double EstimatedAccuracyPercent,
    int EarlyRoundShots,
    double EntryIndexPercent,
    int FlashCount,
    double FlashDurationGivenSeconds,
    int HeGrenadeDamage,
    int BombPlants,
    int BombDefuses);
