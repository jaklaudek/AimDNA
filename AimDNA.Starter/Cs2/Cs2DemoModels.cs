namespace AimDNA.Starter;

internal sealed record Cs2DemoParseResult(
    string DemoPath,
    DateTimeOffset ParsedAtUtc,
    string? DemoVersionName,
    string? MapName,
    string? ServerName,
    string? ClientName,
    int? TickCount,
    int? PlaybackTicks,
    double? PlaybackTimeSeconds,
    bool? IsTvRecording,
    IReadOnlyList<Cs2DemoPlayer> Players,
    IReadOnlyList<int> RoundStartTicks,
    IReadOnlyList<Cs2WeaponFireEvent> WeaponFireEvents,
    IReadOnlyList<Cs2PlayerStateSample> PlayerStateSamples,
    IReadOnlyList<Cs2CombatEvent> CombatEvents,
    IReadOnlyList<Cs2LocalPlayerHint> LocalPlayerHints,
    IReadOnlyList<Cs2UtilityEvent> UtilityEvents,
    IReadOnlyList<Cs2ObjectiveEvent> ObjectiveEvents,
    IReadOnlyList<Cs2BehavioralProfileDemo> BehavioralProfiles,
    double? TickRate = null,
    int? MatchStartTick = null,
    /// <summary>Unclamped match start; negative when the match went live before recording began.</summary>
    int? MatchStartTickRaw = null,
    string? MatchStartSource = null,
    IReadOnlyList<Cs2EconomySnapshot>? EconomySnapshots = null,
    IReadOnlyList<Cs2RoundEndEvent>? RoundEndEvents = null,
    /// <summary>Throw / detonate / destroy with optional densified <see cref="Cs2GrenadeEvent.Trajectory"/> (Go parser).</summary>
    IReadOnlyList<Cs2GrenadeEvent>? GrenadeEvents = null,
    IReadOnlyList<Cs2WeaponSkinUsage>? WeaponSkinUsages = null,
    /// <summary>Valve <c>game_type</c> convar from the demo (Go parser).</summary>
    int? GameType = null,
    /// <summary>Valve <c>game_mode</c> convar from the demo (Go parser).</summary>
    int? GameMode = null,
    /// <summary>Stable label: wingman / competitive / casual / other (Go parser).</summary>
    string? GameModeLabel = null);

/// <summary>Per-round economy at freeze-time end (Go parser).</summary>
internal sealed record Cs2EconomySnapshot(
    int? Tick,
    int? RoundIndex,
    IReadOnlyList<Cs2PlayerEconomy>? PlayerEconomy);

internal sealed record Cs2PlayerEconomy(
    string? PlayerName,
    ulong? SteamId,
    int? UserId,
    string? Team,
    int? Money,
    int? EquipmentValue);

internal sealed record Cs2RoundEndEvent(
    int? Tick,
    int? RoundIndex,
    string? Winner,
    int? Reason,
    int? CTAlive,
    int? TAlive);

/// <summary>
/// UserId is unique per connected slot (bots included); SteamId is null for bots.
/// </summary>
internal sealed record Cs2DemoPlayer(
    string Name,
    ulong? SteamId,
    int? UserId,
    string Team,
    int? EntityId = null,
    bool? IsBot = null);

internal sealed record Cs2WeaponFireEvent(
    int? Tick,
    string? PlayerName,
    ulong? SteamId,
    string? Weapon,
    int? UserId = null,
    int? EntityId = null,
    /// <summary>Shooter world position and view yaw at the shot (absent in older parser output).</summary>
    double? X = null,
    double? Y = null,
    double? Z = null,
    double? Yaw = null,
    /// <summary>CS2 paint kit id from weapon entity attributes (0 / null = default / unknown).</summary>
    int? PaintKit = null,
    int? PaintSeed = null,
    double? PaintWear = null,
    int? StatTrak = null,
    string? CustomName = null);

internal sealed record Cs2PlayerStateSample(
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
    bool? IsWalking,
    // Additive Go-extractor fields (ignored when absent in older JSON).
    double? VelocityZ = null,
    bool? IsAirborne = null,
    bool? IsScoped = null,
    double? FlashDurationRemaining = null,
    bool? IsBlind = null,
    int? Health = null,
    int? Armor = null,
    int? Money = null,
    int? EquipmentValue = null,
    string? ActiveWeapon = null,
    bool? IsAlive = null,
    string? TeamSide = null,
    /// <summary>
    /// Living enemy SteamIDs for which this player HasSpotted(enemy) (server mask, not FOV). Humans only.
    /// </summary>
    IReadOnlyList<ulong>? SpottedEnemySteamIds = null,
    bool? HasSpottedAnyEnemy = null,
    int? UserId = null,
    int? EntityId = null,
    /// <summary>Same as <see cref="SpottedEnemySteamIds"/> but keyed by UserId, bots included.</summary>
    IReadOnlyList<int>? SpottedEnemyUserIds = null,
    /// <summary>Scope level of the active weapon (0 none, 1 first zoom, 2 second zoom); meaningful only while <see cref="IsScoped"/>.</summary>
    int? ZoomLevel = null);

internal sealed record Cs2CombatEvent(
    string EventType,
    int? Tick,
    string? AttackerName,
    ulong? AttackerSteamId,
    string? VictimName,
    ulong? VictimSteamId,
    int? HitGroup,
    int? Damage,
    string? Weapon,
    int? AttackerUserId = null,
    int? VictimUserId = null,
    double? AttackerX = null,
    double? AttackerY = null,
    double? AttackerZ = null,
    double? VictimX = null,
    double? VictimY = null,
    double? VictimZ = null,
    /// <summary>Assist data, present on player_death only.</summary>
    string? AssisterName = null,
    ulong? AssisterSteamId = null,
    int? AssisterUserId = null,
    bool? AssistedFlash = null,
    /// <summary>Attacker weapon paint kit (Go parser ≥ paint-kit export).</summary>
    int? PaintKit = null,
    int? PaintSeed = null,
    double? PaintWear = null,
    int? StatTrak = null,
    string? CustomName = null);

/// <summary>Per player × weapon × paint kit aggregates from the Go parser.</summary>
internal sealed record Cs2WeaponSkinUsage(
    string Weapon,
    int PaintKit,
    int Kills,
    int Fires,
    ulong? SteamId = null,
    int? UserId = null,
    string? PlayerName = null,
    double? PaintWear = null,
    int? StatTrak = null,
    string? CustomName = null);

internal sealed record Cs2LocalPlayerHint(
    ulong SteamId,
    int WeaponFireCount,
    int HurtGivenCount,
    int DeathCount,
    int? UserId = null,
    string? PlayerName = null);

internal sealed record Cs2BehavioralProfileDemo(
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
    int BombDefuses,
    int? UserId = null);

internal sealed record Cs2UtilityEvent(
    string EventType,
    int? Tick,
    string? ThrowerName,
    ulong? ThrowerSteamId,
    string? VictimName,
    ulong? VictimSteamId,
    string? Weapon,
    int? Damage,
    double? EffectDurationSeconds,
    int? ThrowerUserId = null,
    int? VictimUserId = null);

internal sealed record Cs2ObjectiveEvent(
    string EventType,
    int? Tick,
    string? PlayerName,
    ulong? PlayerSteamId,
    string? Site,
    int? PlayerUserId = null);

/// <summary>One world-space sample of a grenade projectile (Go parser).</summary>
internal sealed record Cs2TrajectorySample(
    int Tick,
    double X,
    double Y,
    double Z);

/// <summary>
/// Grenade throw / explode / destroy. <see cref="Trajectory"/> is present on destroy (and may be densified).
/// </summary>
internal sealed record Cs2GrenadeEvent(
    string EventType,
    int? Tick,
    string? ThrowerName,
    ulong? ThrowerSteamId,
    string? GrenadeType,
    double? X = null,
    double? Y = null,
    double? Z = null,
    int? ThrowerUserId = null,
    long? ProjectileId = null,
    IReadOnlyList<Cs2TrajectorySample>? Trajectory = null);
