namespace AimDNA.Ingest;

/// <summary>
/// Builds grenade trajectory polylines and flash-bang efficiency markers for the map radar.
/// Layer keys: flash / smoke / he / molotov (incendiary folded into molotov).
/// </summary>
public static class GrenadeRadar
{
    public const string LayerFlash = "flash";
    public const string LayerSmoke = "smoke";
    public const string LayerHe = "he";
    public const string LayerMolotov = "molotov";

    /// <summary>Max ticks after flash_explode to attribute a flash_effect to that bang.</summary>
    public const int FlashEffectWindowTicks = 128;

    public static string? LayerOf(string? grenadeType)
    {
        if (string.IsNullOrWhiteSpace(grenadeType))
        {
            return null;
        }

        var w = grenadeType.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase)
            ? grenadeType
            : "weapon_" + grenadeType;
        return w.ToLowerInvariant() switch
        {
            "weapon_flashbang" => LayerFlash,
            "weapon_smokegrenade" => LayerSmoke,
            "weapon_hegrenade" => LayerHe,
            "weapon_molotov" or "weapon_incgrenade" or "weapon_inferno" => LayerMolotov,
            _ => null
        };
    }

    public static IReadOnlyList<GrenadeTrajectory> BuildTrajectories(
        IEnumerable<GrenadeThrowOrPath> events,
        Func<int, int?> roundOfTick)
    {
        var list = new List<GrenadeTrajectory>();
        foreach (var e in events)
        {
            if (!string.Equals(e.EventType, "destroy", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var layer = LayerOf(e.GrenadeType);
            if (layer is null || e.Points is not { Count: >= 2 })
            {
                continue;
            }

            var pts = e.Points
                .Where(p => Math.Abs(p.X) + Math.Abs(p.Y) + Math.Abs(p.Z) > 1)
                .Select(p => new GrenadePathPoint(p.X, p.Y, p.Z, p.Tick == 0 ? null : p.Tick))
                .ToList();
            if (pts.Count < 2)
            {
                continue;
            }

            var round = roundOfTick(e.Tick) ?? 0;
            list.Add(new GrenadeTrajectory(
                layer,
                round,
                e.ThrowerSteamId,
                e.ThrowerName,
                e.GrenadeType,
                pts));
        }

        return list;
    }

    /// <summary>
    /// Pairs each local flash_explode with nearby flash_effect rows (same thrower) to score blind time.
    /// Each effect is attributed to the latest explode at or before its tick within <see cref="FlashEffectWindowTicks"/>.
    /// </summary>
    public static FlashEfficiencyReport BuildFlashEfficiency(
        IEnumerable<GrenadeDetonation> detonations,
        IEnumerable<FlashEffect> effects,
        ulong localSteamId,
        Func<int, int?> roundOfTick)
    {
        // Source 2 demos can emit duplicate flash_explode (native + Source-1 mimic) on the same tick.
        var flashes = detonations
            .Where(d => string.Equals(d.EventType, "flash_explode", StringComparison.OrdinalIgnoreCase)
                        && d.ThrowerSteamId == localSteamId
                        && d.X is not null && d.Y is not null)
            .GroupBy(d => (d.Tick, d.ThrowerSteamId, Xx: (int)Math.Round(d.X!.Value), Yy: (int)Math.Round(d.Y!.Value)))
            .Select(g => g.First())
            .OrderBy(d => d.Tick)
            .ToList();

        var bag = flashes.Select(_ => (Enemies: 0, Mates: 0, EBlind: 0d, MBlind: 0d)).ToList();

        foreach (var fx in effects.Where(e => e.ThrowerSteamId == localSteamId && e.EffectDurationSeconds is > 0))
        {
            if (fx.VictimSteamId == localSteamId)
            {
                continue; // self-flash counted neither as enemy nor mate hit
            }

            var best = -1;
            for (var i = 0; i < flashes.Count; i++)
            {
                var bang = flashes[i];
                if (bang.Tick > fx.Tick || fx.Tick - bang.Tick > FlashEffectWindowTicks)
                {
                    continue;
                }

                if (best < 0 || bang.Tick >= flashes[best].Tick)
                {
                    best = i;
                }
            }

            if (best < 0)
            {
                continue;
            }

            var dur = fx.EffectDurationSeconds ?? 0;
            var cur = bag[best];
            if (fx.IsTeammate)
            {
                bag[best] = (cur.Enemies, cur.Mates + 1, cur.EBlind, cur.MBlind + dur);
            }
            else
            {
                bag[best] = (cur.Enemies + 1, cur.Mates, cur.EBlind + dur, cur.MBlind);
            }
        }

        var markers = new List<FlashBangMarker>(flashes.Count);
        double enemyBlind = 0, mateBlind = 0;
        var enemyHits = 0;
        var mateHits = 0;
        var withEnemyBlind = 0;
        for (var i = 0; i < flashes.Count; i++)
        {
            var bang = flashes[i];
            var (enemies, mates, eBlind, mBlind) = bag[i];
            enemyBlind += eBlind;
            mateBlind += mBlind;
            enemyHits += enemies;
            mateHits += mates;
            if (enemies > 0)
            {
                withEnemyBlind++;
            }

            markers.Add(new FlashBangMarker(
                bang.X!.Value, bang.Y!.Value, bang.Z ?? 0, roundOfTick(bang.Tick) ?? 0, bang.Tick,
                enemies, mates, eBlind, mBlind, enemies > 0));
        }

        return new FlashEfficiencyReport(
            markers,
            flashes.Count,
            withEnemyBlind,
            enemyHits,
            mateHits,
            enemyBlind,
            mateBlind);
    }
}

public sealed record GrenadePathPoint(double X, double Y, double Z, int? Tick);

public sealed record GrenadeThrowOrPath(
    string EventType,
    int Tick,
    string? GrenadeType,
    ulong? ThrowerSteamId,
    string? ThrowerName,
    IReadOnlyList<GrenadePathPoint>? Points);

public sealed record GrenadeTrajectory(
    string Layer,
    int Round,
    ulong? ThrowerSteamId,
    string? ThrowerName,
    string? GrenadeType,
    IReadOnlyList<GrenadePathPoint> Points);

public sealed record GrenadeDetonation(
    string EventType,
    int Tick,
    ulong? ThrowerSteamId,
    double? X,
    double? Y,
    double? Z);

public sealed record FlashEffect(
    int Tick,
    ulong? ThrowerSteamId,
    ulong? VictimSteamId,
    int? VictimUserId,
    double? EffectDurationSeconds,
    bool IsTeammate = false);

public sealed record FlashBangMarker(
    double X,
    double Y,
    double Z,
    int Round,
    int Tick,
    int EnemiesFlashed,
    int TeammatesFlashed,
    double EnemyBlindSeconds,
    double TeammateBlindSeconds,
    bool HitEnemy);

public sealed record FlashEfficiencyReport(
    IReadOnlyList<FlashBangMarker> Markers,
    int FlashesThrown,
    int FlashesWithEnemyBlind,
    int EnemyBlindHits,
    int TeammateBlindHits,
    double EnemyBlindSeconds,
    double TeammateBlindSeconds);
