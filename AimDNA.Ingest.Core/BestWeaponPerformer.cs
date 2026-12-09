namespace AimDNA.Ingest;

/// <summary>
/// Picks the local player's best-performing gun from Combat.ByWeapon (+ optional per-kill TTK).
/// Weights: kill share, accuracy, HS% among hits, and faster median TTK. Knives / utility are excluded.
/// </summary>
public static class BestWeaponPerformer
{
    public const double KillShareWeight = 0.40;
    public const double AccuracyWeight = 0.25;
    public const double HeadshotWeight = 0.20;
    public const double TtkWeight = 0.15;
    /// <summary>TTK at or above this (ms) scores 0 on the TTK term.</summary>
    public const double TtkSoftCapMs = 2000d;

    private static readonly string[] ExcludedMarkers =
    {
        "knife", "bayonet", "melee", "fists", "axe", "hammer", "spanner",
        "grenade", "flashbang", "molotov", "incgrenade", "inferno", "decoy", "snowball",
        "c4", "healthshot", "breachcharge", "bumpmine", "shield", "taser", "world", "unknown"
    };

    public static BestWeaponResult? Select(
        IReadOnlyList<WeaponCombatBucket> byWeapon,
        IReadOnlyDictionary<string, double?>? medianTtkByWeapon = null)
    {
        if (byWeapon is null || byWeapon.Count == 0)
        {
            return null;
        }

        var guns = byWeapon
            .Where(w => !string.IsNullOrWhiteSpace(w.Key) && IsGun(w.Key) && w.Kills > 0)
            .ToList();
        if (guns.Count == 0)
        {
            return null;
        }

        var totalKills = guns.Sum(w => w.Kills);
        if (totalKills <= 0)
        {
            return null;
        }

        BestWeaponCandidate? best = null;
        foreach (var w in guns)
        {
            var killShare = w.Kills / (double)totalKills;
            var accuracy = Clamp01(w.Accuracy);
            var hs = Clamp01(w.HeadshotHitShare);
            var ttkMs = medianTtkByWeapon is not null && medianTtkByWeapon.TryGetValue(Normalize(w.Key), out var t)
                ? t
                : null;
            var ttkScore = TtkToScore(ttkMs);
            var score = Round(
                KillShareWeight * killShare
                + AccuracyWeight * accuracy
                + HeadshotWeight * hs
                + TtkWeight * ttkScore);

            var cand = new BestWeaponCandidate(w, score, killShare, accuracy, hs, ttkMs, ttkScore);
            if (best is null
                || cand.Score > best.Score
                || (Math.Abs(cand.Score - best.Score) < 1e-9 && cand.Bucket.Kills > best.Bucket.Kills)
                || (Math.Abs(cand.Score - best.Score) < 1e-9
                    && cand.Bucket.Kills == best.Bucket.Kills
                    && string.Compare(cand.Bucket.Key, best.Bucket.Key, StringComparison.OrdinalIgnoreCase) < 0))
            {
                best = cand;
            }
        }

        if (best is null)
        {
            return null;
        }

        return new BestWeaponResult(
            Normalize(best.Bucket.Key),
            best.Score,
            Round(best.KillShare),
            best.Accuracy > 0 || best.Bucket.Accuracy.HasValue ? Round(best.Accuracy) : null,
            best.Hs > 0 || best.Bucket.HeadshotHitShare.HasValue ? Round(best.Hs) : null,
            best.TtkMs is double ms ? Math.Round(ms, 1) : null,
            best.Bucket.Kills,
            best.Bucket.Shots,
            best.Bucket.Hits,
            best.Bucket.HeadshotHits,
            best.Bucket.Damage,
            totalKills,
            Definition);
    }

    /// <summary>Median TTK (ms) per normalized weapon key from kill samples that have TTK.</summary>
    public static Dictionary<string, double?> MedianTtkByWeapon(IEnumerable<WeaponTtkSample> samples)
    {
        var groups = new Dictionary<string, List<double>>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in samples)
        {
            if (string.IsNullOrWhiteSpace(s.Weapon) || s.TtkMs is not double ms || ms < 0)
            {
                continue;
            }

            var key = Normalize(s.Weapon);
            if (!groups.TryGetValue(key, out var list))
            {
                list = new List<double>();
                groups[key] = list;
            }

            list.Add(ms);
        }

        var result = new Dictionary<string, double?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, list) in groups)
        {
            list.Sort();
            result[key] = list.Count == 0 ? null : MedianSorted(list);
        }

        return result;
    }

    public static bool IsGun(string? weapon)
    {
        if (string.IsNullOrWhiteSpace(weapon))
        {
            return false;
        }

        foreach (var marker in ExcludedMarkers)
        {
            if (weapon.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    public static string Normalize(string weapon) =>
        weapon.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase) ? weapon.ToLowerInvariant() : "weapon_" + weapon.ToLowerInvariant();

    public static double TtkToScore(double? ttkMs)
    {
        if (ttkMs is not double ms || ms < 0)
        {
            return 0.5; // missing TTK → neutral so kill share / accuracy still decide
        }

        return Clamp01(1d - ms / TtkSoftCapMs);
    }

    public const string Definition =
        "Best Performer = 0.40·udział killi + 0.25·celność + 0.20·HS% trafień + 0.15·score TTK "
        + "(szybszy mediana onset→kill jest lepsza; brak TTK = 0.5). Tylko broń palna z ≥1 killem.";

    private static double MedianSorted(IReadOnlyList<double> sorted)
    {
        var n = sorted.Count;
        if (n == 0)
        {
            return 0;
        }

        return n % 2 == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) / 2d;
    }

    private static double Clamp01(double? v) =>
        v is null ? 0d : Math.Clamp(v.Value, 0d, 1d);

    private static double Round(double v) => Math.Round(v, 4);

    private sealed record BestWeaponCandidate(
        WeaponCombatBucket Bucket,
        double Score,
        double KillShare,
        double Accuracy,
        double Hs,
        double? TtkMs,
        double TtkScore);
}

public sealed record WeaponCombatBucket(
    string Key,
    int Shots,
    int Hits,
    int HeadshotHits,
    int Kills,
    int Damage,
    double? Accuracy,
    double? HeadshotHitShare);

public sealed record WeaponTtkSample(string? Weapon, double? TtkMs);

public sealed record BestWeaponResult(
    string WeaponKey,
    double Score,
    double KillShare,
    double? Accuracy,
    double? HeadshotHitShare,
    double? MedianTtkMs,
    int Kills,
    int Shots,
    int Hits,
    int HeadshotHits,
    int Damage,
    int TotalGunKills,
    string Definition);
