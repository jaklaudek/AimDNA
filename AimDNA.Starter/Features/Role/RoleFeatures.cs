namespace AimDNA.Starter;

/// <summary>
/// Role metrics of the local player computed from the parsed demo only (no mouse log, so they exist even when sync failed):
/// opening duels, trades, clutches, utility, weapon mix and positioning relative to the team. They feed the archetype rules
/// in <see cref="PlayerArchetypes"/>; every value is a plain count or ratio that can be re-derived from the demo events.
/// </summary>
internal sealed record RoleFeatures(
    int Rounds,
    int RoundsT,
    int RoundsCt,
    int Kills,
    int Deaths,
    int Assists,
    double KillsPerRound,
    double DeathsPerRound,
    double? KastRate,
    double SurvivalRate,
    OpeningDuelFeatures Opening,
    TradeFeatures Trades,
    ClutchFeatures Clutch,
    UtilityRoleFeatures Utility,
    WeaponRoleFeatures Weapons,
    SideRoleStats T,
    SideRoleStats Ct,
    string Note);

/// <param name="Attempts">Rounds in which the local player was the killer or the victim of the first kill of the round.</param>
/// <param name="AttemptRate">Attempts per round. An average player is involved in about 2 / 10 = 0.2 opening duels per round.</param>
/// <param name="SuccessRate">Opening kills / attempts; null below 4 attempts.</param>
internal sealed record OpeningDuelFeatures(
    int OpeningKills,
    int OpeningDeaths,
    int Attempts,
    double AttemptRate,
    double? SuccessRate);

/// <param name="TradeKills">Local kills of a player who had killed a teammate within <see cref="RoleFeatureCalculator.TradeWindowSeconds"/>.</param>
/// <param name="TeammateDeathsWhileAlive">Teammate deaths to an enemy while the local player was still alive (trade opportunities).</param>
/// <param name="DeathsTraded">Local deaths avenged by a teammate within the window.</param>
internal sealed record TradeFeatures(
    int TradeKills,
    double? TradeKillShare,
    int TeammateDeathsWhileAlive,
    double? TradeConversionRate,
    int DeathsTraded,
    double? TradedDeathShare);

/// <param name="Situations">Moments when the local player was the last living teammate against at least one enemy.</param>
/// <param name="Wins">Situations in which the local team won the round.</param>
internal sealed record ClutchFeatures(
    int Situations,
    int Wins,
    double? WinRate,
    int ClutchKills,
    IReadOnlyList<ClutchRound> Rounds);

internal sealed record ClutchRound(int Round, int EnemiesAlive, bool Won, int Kills);

internal sealed record UtilityRoleFeatures(
    int FlashesThrown,
    int HeGrenadesThrown,
    int SmokesThrown,
    int FireGrenadesThrown,
    int GrenadesThrown,
    double GrenadesPerRound,
    double FlashesPerRound,
    int EnemiesFlashed,
    double EnemyBlindSeconds,
    double EnemyBlindSecondsPerRound,
    int TeammatesFlashed,
    double TeammateBlindSeconds,
    int FlashAssists,
    double FlashAssistsPerRound,
    int UtilityDamage,
    double UtilityDamagePerRound,
    int BombPlants,
    int BombDefuses);

internal sealed record WeaponRoleFeatures(
    int GunShots,
    int SniperShots,
    double? SniperShotShare,
    int AwpShots,
    int AwpKills,
    double? AwpKillShare,
    int AwpRounds,
    double AwpRoundShare,
    int SniperKills);

/// <summary>Timing and positioning on one side (T or CT); rounds without usable samples are left out of the medians.</summary>
/// <param name="MedianFirstContactSec">Seconds from freeze end to the first damage dealt or taken against an enemy.</param>
/// <param name="MedianPathBeforeContactM">Distance walked (2D, metres) from freeze end to first contact or round end.</param>
/// <param name="MedianNearestMateDistM">Median distance to the nearest living teammate, sampled every 0.25 s from 15 s into the round.</param>
/// <param name="LoneShare">Share of samples where the nearest living teammate was farther than <see cref="RoleFeatureCalculator.LoneDistanceMeters"/>.</param>
/// <param name="LateKillShare">Kills made at or after <see cref="RoleFeatureCalculator.LateKillSeconds"/> into the round.</param>
internal sealed record SideRoleStats(
    int Rounds,
    int Kills,
    int Deaths,
    double? MedianFirstContactSec,
    double? MedianPathBeforeContactM,
    double? MedianNearestMateDistM,
    double? LoneShare,
    int MateSamples,
    double? LateKillShare);

internal static class RoleFeatureCalculator
{
    public const double TradeWindowSeconds = 5d;
    public const double LateKillSeconds = 45d;
    public const double PositionStartSeconds = 15d;
    public const int PositionStepTicks = 16;
    public const double LoneDistanceMeters = 25d;
    public const double UnitsToMeters = 0.0254d;
    public const int MinOpeningAttemptsForRate = 4;

    private const string TerroristTeam = "Terrorist";
    private const string CounterTerroristTeam = "CounterTerrorist";

    private static readonly HashSet<string> SniperWeapons = new(StringComparer.OrdinalIgnoreCase)
    {
        "weapon_awp", "weapon_ssg08", "weapon_scar20", "weapon_g3sg1"
    };

    private static readonly HashSet<string> UtilityDamageWeapons = new(StringComparer.OrdinalIgnoreCase)
    {
        "weapon_hegrenade", "weapon_molotov", "weapon_incgrenade", "weapon_inferno"
    };

    public static RoleFeatures? Compute(MatchInputs inputs)
    {
        var demo = inputs.Demo;
        if (demo.EconomySnapshots is not { Count: > 0 } snapshots || demo.RoundEndEvents is not { Count: > 0 } ends)
        {
            return null;
        }

        var tickRate = inputs.TickRate > 0 ? inputs.TickRate : 64d;
        var tradeTicks = (int)Math.Round(TradeWindowSeconds * tickRate);
        var combat = (demo.CombatEvents ?? Array.Empty<Cs2CombatEvent>()).Where(e => e.Tick.HasValue).OrderBy(e => e.Tick).ToList();
        var fires = (demo.WeaponFireEvents ?? Array.Empty<Cs2WeaponFireEvent>()).Where(e => e.Tick.HasValue).ToList();
        var utility = (demo.UtilityEvents ?? Array.Empty<Cs2UtilityEvent>()).Where(e => e.Tick.HasValue).ToList();
        var objectives = (demo.ObjectiveEvents ?? Array.Empty<Cs2ObjectiveEvent>()).Where(e => e.Tick.HasValue).ToList();
        var frameTicks = new Dictionary<int, int[]>();

        int rounds = 0, roundsT = 0, roundsCt = 0, kills = 0, deaths = 0, assists = 0, survived = 0, kastRounds = 0;
        int openingKills = 0, openingDeaths = 0;
        int tradeKills = 0, mateDeathsAlive = 0, deathsTraded = 0;
        var clutchRounds = new List<ClutchRound>();
        int flashes = 0, he = 0, smokes = 0, fire = 0, enemiesFlashed = 0, mateFlashed = 0, flashAssists = 0, utilDamage = 0;
        int plants = 0, defuses = 0;
        double enemyBlind = 0, mateBlind = 0;
        int gunShots = 0, sniperShots = 0, awpShots = 0, awpKills = 0, sniperKills = 0, awpRounds = 0;

        var side = new Dictionary<string, SideAccumulator>
        {
            [TerroristTeam] = new(),
            [CounterTerroristTeam] = new()
        };

        foreach (var snapshot in snapshots.OrderBy(s => s.RoundIndex))
        {
            var end = ends.FirstOrDefault(e => e.RoundIndex == snapshot.RoundIndex);
            if (snapshot.Tick is not int t0 || end?.Tick is not int t1 || t1 <= t0 || snapshot.PlayerEconomy is null)
            {
                continue;
            }

            var teamByUser = new Dictionary<int, string>();
            var teamBySteam = new Dictionary<ulong, string>();
            string? localTeam = null;
            int? localUser = null;
            foreach (var entry in snapshot.PlayerEconomy.Where(p => p.Team is TerroristTeam or CounterTerroristTeam))
            {
                if (entry.UserId.HasValue)
                {
                    teamByUser[entry.UserId.Value] = entry.Team!;
                }

                if (entry.SteamId is > 0)
                {
                    teamBySteam[entry.SteamId.Value] = entry.Team!;
                }

                if (inputs.Local.Matches(entry.UserId, entry.SteamId))
                {
                    localTeam = entry.Team;
                    localUser = entry.UserId;
                }
            }

            if (localTeam is null)
            {
                continue;
            }

            string? TeamOf(int? userId, ulong? steam) =>
                userId.HasValue && teamByUser.TryGetValue(userId.Value, out var tu) ? tu
                : steam is > 0 && teamBySteam.TryGetValue(steam.Value, out var ts) ? ts
                : null;

            bool IsLocal(int? userId, ulong? steam) => inputs.Local.Matches(userId, steam);
            bool IsMate(int? userId, ulong? steam) => TeamOf(userId, steam) == localTeam && !IsLocal(userId, steam);
            bool IsEnemy(int? userId, ulong? steam) => TeamOf(userId, steam) is { } t && t != localTeam;
            bool HasAttacker(Cs2CombatEvent e) => !string.IsNullOrWhiteSpace(e.AttackerName);
            string EnemyTeam() => localTeam == TerroristTeam ? CounterTerroristTeam : TerroristTeam;

            rounds++;
            var acc = side[localTeam];
            acc.Rounds++;
            if (localTeam == TerroristTeam)
            {
                roundsT++;
            }
            else
            {
                roundsCt++;
            }

            var inRound = combat.Where(e => e.Tick >= t0 && e.Tick <= t1).ToList();
            var roundDeaths = inRound.Where(e => e.EventType == "player_death").OrderBy(e => e.Tick).ToList();

            var firstKill = roundDeaths.FirstOrDefault(e =>
                HasAttacker(e) && e.AttackerUserId != e.VictimUserId && IsEnemy(e.VictimUserId, e.VictimSteamId) != IsEnemy(e.AttackerUserId, e.AttackerSteamId));
            if (firstKill is not null)
            {
                if (IsLocal(firstKill.AttackerUserId, firstKill.AttackerSteamId))
                {
                    openingKills++;
                }
                else if (IsLocal(firstKill.VictimUserId, firstKill.VictimSteamId))
                {
                    openingDeaths++;
                }
            }

            var localDeath = roundDeaths.FirstOrDefault(e => IsLocal(e.VictimUserId, e.VictimSteamId));
            var deathTick = localDeath?.Tick ?? t1;
            var survivedRound = localDeath is null;
            if (survivedRound)
            {
                survived++;
            }

            var localKillsHere = new List<Cs2CombatEvent>();
            foreach (var d in roundDeaths)
            {
                var attackerLocal = HasAttacker(d) && IsLocal(d.AttackerUserId, d.AttackerSteamId);
                var victimEnemy = IsEnemy(d.VictimUserId, d.VictimSteamId);
                if (attackerLocal && victimEnemy)
                {
                    localKillsHere.Add(d);
                }

                if (d.AssisterName is not null && IsLocal(d.AssisterUserId, d.AssisterSteamId) && !attackerLocal)
                {
                    assists++;
                }
            }

            var roundKills = localKillsHere.Count;
            kills += roundKills;
            if (localDeath is not null)
            {
                deaths++;
                acc.Deaths++;
            }

            acc.Kills += roundKills;
            acc.LateKills += localKillsHere.Count(k => (k.Tick!.Value - t0) / tickRate >= LateKillSeconds);

            foreach (var k in localKillsHere)
            {
                var weapon = k.Weapon;
                if (string.Equals(weapon, "weapon_awp", StringComparison.OrdinalIgnoreCase))
                {
                    awpKills++;
                }

                if (weapon is not null && SniperWeapons.Contains(weapon))
                {
                    sniperKills++;
                }
            }

            var tradedDeath = false;
            foreach (var d in roundDeaths)
            {
                if (!HasAttacker(d) || !IsEnemy(d.AttackerUserId, d.AttackerSteamId))
                {
                    continue;
                }

                if (IsMate(d.VictimUserId, d.VictimSteamId))
                {
                    if (localDeath is null || d.Tick < localDeath.Tick)
                    {
                        mateDeathsAlive++;
                    }

                    if (localKillsHere.Any(k => k.Tick > d.Tick && k.Tick - d.Tick <= tradeTicks &&
                                                SamePlayer(k.VictimUserId, k.VictimSteamId, d.AttackerUserId, d.AttackerSteamId)))
                    {
                        tradeKills++;
                    }
                }
                else if (IsLocal(d.VictimUserId, d.VictimSteamId))
                {
                    var avenged = roundDeaths.Any(k => k.Tick > d.Tick && k.Tick - d.Tick <= tradeTicks && HasAttacker(k) &&
                                                       IsMate(k.AttackerUserId, k.AttackerSteamId) &&
                                                       SamePlayer(k.VictimUserId, k.VictimSteamId, d.AttackerUserId, d.AttackerSteamId));
                    if (avenged)
                    {
                        deathsTraded++;
                        tradedDeath = true;
                    }
                }
            }

            var assistedHere = roundDeaths.Any(d => d.AssisterName is not null && IsLocal(d.AssisterUserId, d.AssisterSteamId));
            if (roundKills > 0 || assistedHere || survivedRound || tradedDeath)
            {
                kastRounds++;
            }

            ClutchRound? clutch = null;
            var alive = new Dictionary<string, HashSet<int>>
            {
                [TerroristTeam] = snapshot.PlayerEconomy.Where(p => p.Team == TerroristTeam && p.UserId.HasValue).Select(p => p.UserId!.Value).ToHashSet(),
                [CounterTerroristTeam] = snapshot.PlayerEconomy.Where(p => p.Team == CounterTerroristTeam && p.UserId.HasValue).Select(p => p.UserId!.Value).ToHashSet()
            };
            foreach (var d in roundDeaths)
            {
                if (d.VictimUserId is int victim)
                {
                    foreach (var set in alive.Values)
                    {
                        set.Remove(victim);
                    }
                }

                if (clutch is null && localUser is int lu && alive[localTeam].Count == 1 && alive[localTeam].Contains(lu) &&
                    alive[EnemyTeam()].Count > 0)
                {
                    var tick = d.Tick!.Value;
                    var won = end.Winner == localTeam;
                    var clutchKills = localKillsHere.Count(k => k.Tick >= tick);
                    clutch = new ClutchRound(snapshot.RoundIndex ?? rounds, alive[EnemyTeam()].Count, won, clutchKills);
                }
            }

            if (clutch is not null)
            {
                clutchRounds.Add(clutch);
            }

            int? contactTick = null;
            foreach (var e in inRound)
            {
                if (e.EventType is not ("player_hurt" or "player_death") || !HasAttacker(e) || e.AttackerUserId == e.VictimUserId)
                {
                    continue;
                }

                var dealt = IsLocal(e.AttackerUserId, e.AttackerSteamId) && IsEnemy(e.VictimUserId, e.VictimSteamId);
                var taken = IsLocal(e.VictimUserId, e.VictimSteamId) && IsEnemy(e.AttackerUserId, e.AttackerSteamId);
                if (dealt || taken)
                {
                    contactTick = e.Tick;
                    break;
                }
            }

            if (contactTick.HasValue)
            {
                acc.FirstContact.Add((contactTick.Value - t0) / tickRate);
            }

            var pathEnd = Math.Min(Math.Min(contactTick ?? t1, deathTick), t1);
            var path = PathLengthMeters(inputs.LocalFrames, t0, pathEnd, frameTicks, -1);
            if (path.HasValue)
            {
                acc.Path.Add(path.Value);
            }

            var mates = snapshot.PlayerEconomy
                .Where(p => p.Team == localTeam && p.UserId.HasValue && !IsLocal(p.UserId, p.SteamId))
                .Select(p => p.UserId!.Value)
                .ToList();
            var sampleStart = t0 + (int)Math.Round(PositionStartSeconds * tickRate);
            for (var tick = sampleStart; tick <= Math.Min(deathTick, t1); tick += PositionStepTicks)
            {
                var me = FrameAt(inputs.LocalFrames, tick, frameTicks, -1);
                if (me is null)
                {
                    continue;
                }

                double? nearest = null;
                foreach (var mate in mates)
                {
                    if (!inputs.FramesByUserId.TryGetValue(mate, out var mateFrames))
                    {
                        continue;
                    }

                    var other = FrameAt(mateFrames, tick, frameTicks, mate);
                    if (other is null)
                    {
                        continue;
                    }

                    var dist = Distance2D(me, other) * UnitsToMeters;
                    nearest = nearest.HasValue ? Math.Min(nearest.Value, dist) : dist;
                }

                if (nearest.HasValue)
                {
                    acc.NearestMate.Add(nearest.Value);
                }
            }

            var roundFires = fires.Where(f => f.Tick >= t0 && f.Tick <= t1 && inputs.Local.Matches(f.UserId, f.SteamId)).ToList();
            var usedAwp = roundKills > 0 && localKillsHere.Any(k => string.Equals(k.Weapon, "weapon_awp", StringComparison.OrdinalIgnoreCase));
            foreach (var f in roundFires)
            {
                var weapon = f.Weapon ?? "";
                switch (weapon.ToLowerInvariant())
                {
                    case "weapon_flashbang":
                        flashes++;
                        break;
                    case "weapon_hegrenade":
                        he++;
                        break;
                    case "weapon_smokegrenade":
                        smokes++;
                        break;
                    case "weapon_molotov":
                    case "weapon_incgrenade":
                        fire++;
                        break;
                }

                if (WeaponClassifier.IsClickFiredGun(weapon))
                {
                    gunShots++;
                    if (SniperWeapons.Contains(weapon))
                    {
                        sniperShots++;
                    }

                    if (string.Equals(weapon, "weapon_awp", StringComparison.OrdinalIgnoreCase))
                    {
                        awpShots++;
                        usedAwp = true;
                    }
                }
            }

            if (usedAwp)
            {
                awpRounds++;
            }

            foreach (var u in utility.Where(u => u.Tick >= t0 && u.Tick <= t1 && u.EventType == "flash_effect"
                                                && inputs.Local.Matches(u.ThrowerUserId, u.ThrowerSteamId)))
            {
                var dur = u.EffectDurationSeconds ?? 0d;
                if (IsEnemy(u.VictimUserId, u.VictimSteamId))
                {
                    enemiesFlashed++;
                    enemyBlind += dur;
                }
                else if (IsMate(u.VictimUserId, u.VictimSteamId))
                {
                    mateFlashed++;
                    mateBlind += dur;
                }
            }

            flashAssists += roundDeaths.Count(d => d.AssistedFlash == true && d.AssisterName is not null && IsLocal(d.AssisterUserId, d.AssisterSteamId));
            utilDamage += inRound
                .Where(e => e.EventType == "player_hurt" && e.Weapon is not null && UtilityDamageWeapons.Contains(e.Weapon) &&
                            HasAttacker(e) && IsLocal(e.AttackerUserId, e.AttackerSteamId) && IsEnemy(e.VictimUserId, e.VictimSteamId))
                .Sum(e => e.Damage ?? 0);

            plants += objectives.Count(o => o.EventType == "bomb_planted" && o.Tick >= t0 && o.Tick <= t1 && inputs.Local.Matches(o.PlayerUserId, o.PlayerSteamId));
            defuses += objectives.Count(o => o.EventType == "bomb_defused" && o.Tick >= t0 && o.Tick <= t1 && inputs.Local.Matches(o.PlayerUserId, o.PlayerSteamId));
        }

        if (rounds == 0)
        {
            return null;
        }

        var attempts = openingKills + openingDeaths;
        var opening = new OpeningDuelFeatures(
            openingKills,
            openingDeaths,
            attempts,
            Round(attempts / (double)rounds),
            attempts >= MinOpeningAttemptsForRate ? Round(openingKills / (double)attempts) : null);

        var trades = new TradeFeatures(
            tradeKills,
            kills >= 5 ? Round(tradeKills / (double)kills) : null,
            mateDeathsAlive,
            mateDeathsAlive >= 5 ? Round(tradeKills / (double)mateDeathsAlive) : null,
            deathsTraded,
            deaths >= 5 ? Round(deathsTraded / (double)deaths) : null);

        var clutchWins = clutchRounds.Count(c => c.Won);
        var clutch2 = new ClutchFeatures(
            clutchRounds.Count,
            clutchWins,
            clutchRounds.Count >= 3 ? Round(clutchWins / (double)clutchRounds.Count) : null,
            clutchRounds.Sum(c => c.Kills),
            clutchRounds);

        var grenades = flashes + he + smokes + fire;
        double Per(double x) => Round(x / rounds);
        var util = new UtilityRoleFeatures(
            flashes, he, smokes, fire, grenades, Per(grenades), Per(flashes),
            enemiesFlashed, Round(enemyBlind), Per(enemyBlind), mateFlashed, Round(mateBlind),
            flashAssists, Per(flashAssists), utilDamage, Per(utilDamage), plants, defuses);

        var weapons = new WeaponRoleFeatures(
            gunShots,
            sniperShots,
            gunShots >= 30 ? Round(sniperShots / (double)gunShots) : null,
            awpShots,
            awpKills,
            kills >= 5 ? Round(awpKills / (double)kills) : null,
            awpRounds,
            Round(awpRounds / (double)rounds),
            sniperKills);

        return new RoleFeatures(
            rounds, roundsT, roundsCt, kills, deaths, assists,
            Round(kills / (double)rounds), Round(deaths / (double)rounds),
            Round(kastRounds / (double)rounds),
            Round(survived / (double)rounds),
            opening, trades, clutch2, util, weapons,
            side[TerroristTeam].ToStats(),
            side[CounterTerroristTeam].ToStats(),
            "Demo-only role metrics of the local player. Opening = first kill of the round between opposing players; trade window " +
            $"{TradeWindowSeconds:0} s; clutch = last living teammate vs >= 1 enemy, won when the team won the round; contact = first damage " +
            $"dealt or taken against an enemy; nearest-mate distance sampled every {PositionStepTicks} ticks from {PositionStartSeconds:0} s into the round.");
    }

    private static bool SamePlayer(int? userA, ulong? steamA, int? userB, ulong? steamB)
    {
        if (userA.HasValue && userB.HasValue)
        {
            return userA.Value == userB.Value;
        }

        return steamA is > 0 && steamA == steamB;
    }

    private static Cs2PlayerStateSample? FrameAt(
        IReadOnlyList<Cs2PlayerStateSample> frames,
        int tick,
        Dictionary<int, int[]> cache,
        int cacheKey)
    {
        if (frames.Count == 0)
        {
            return null;
        }

        if (!cache.TryGetValue(cacheKey, out var ticks) || ticks.Length != frames.Count)
        {
            ticks = frames.Select(f => f.Tick ?? 0).ToArray();
            cache[cacheKey] = ticks;
        }

        var i = Array.BinarySearch(ticks, tick);
        if (i < 0)
        {
            i = ~i - 1;
        }

        if (i < 0)
        {
            return null;
        }

        var frame = frames[i];
        if (tick - ticks[i] > 8 || frame.IsAlive == false || frame.X is null || frame.Y is null)
        {
            return null;
        }

        return frame;
    }

    private static double Distance2D(Cs2PlayerStateSample a, Cs2PlayerStateSample b)
    {
        var dx = a.X!.Value - b.X!.Value;
        var dy = a.Y!.Value - b.Y!.Value;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static double? PathLengthMeters(
        IReadOnlyList<Cs2PlayerStateSample> frames,
        int from,
        int to,
        Dictionary<int, int[]> cache,
        int cacheKey)
    {
        Cs2PlayerStateSample? previous = null;
        var length = 0d;
        var used = 0;
        for (var tick = from; tick <= to; tick += PositionStepTicks)
        {
            var frame = FrameAt(frames, tick, cache, cacheKey);
            if (frame is null)
            {
                continue;
            }

            if (previous is not null)
            {
                length += Distance2D(previous, frame);
            }

            previous = frame;
            used++;
        }

        return used >= 3 ? Round(length * UnitsToMeters) : null;
    }

    private static double Round(double value) => Math.Round(value, 3);

    private static double? Median(List<double> values)
    {
        if (values.Count == 0)
        {
            return null;
        }

        var sorted = values.OrderBy(v => v).ToList();
        var mid = sorted.Count / 2;
        return Round(sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2d);
    }

    private sealed class SideAccumulator
    {
        public int Rounds;
        public int Kills;
        public int Deaths;
        public int LateKills;
        public readonly List<double> FirstContact = new();
        public readonly List<double> Path = new();
        public readonly List<double> NearestMate = new();

        public SideRoleStats ToStats() => new(
            Rounds,
            Kills,
            Deaths,
            Median(FirstContact),
            Median(Path),
            Median(NearestMate),
            NearestMate.Count == 0 ? null : Round(NearestMate.Count(d => d > LoneDistanceMeters) / (double)NearestMate.Count),
            NearestMate.Count,
            Kills >= 3 ? Round(LateKills / (double)Kills) : null);
    }
}
