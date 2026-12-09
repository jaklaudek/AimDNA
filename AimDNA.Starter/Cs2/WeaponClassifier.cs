namespace AimDNA.Starter;

/// <summary>
/// Decides which <c>weapon_fire</c> events may anchor/validate click sync.
/// Melee fires repeatedly while Mouse1 is held (auto-swing) and its event timing differs from guns;
/// grenades fire on release, C4/healthshot on a hold — none of them is 1:1 with a Mouse1_Down.
/// </summary>
internal static class WeaponClassifier
{
    private static readonly string[] NonClickFiredMarkers =
    {
        "knife", "bayonet", "melee", "fists", "axe", "hammer", "spanner",
        "grenade", "flashbang", "molotov", "decoy", "snowball",
        "c4", "healthshot", "breachcharge", "bumpmine", "shield",
        // demoinfocs types projectile-spawn fires (HE/flash/smoke throws) as weapon_unknown.
        "unknown"
    };

    public static bool IsClickFiredGun(string? weapon)
    {
        if (string.IsNullOrWhiteSpace(weapon))
        {
            return false;
        }

        foreach (var marker in NonClickFiredMarkers)
        {
            if (weapon.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    // Seconds between shots (CS2 weapon cycletime, primary fire). Revolver uses its hammer-pull delay.
    private static readonly Dictionary<string, double> CycleTimeSeconds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["weapon_glock"] = 0.15,
        ["weapon_usp_silencer"] = 0.17,
        ["weapon_hkp2000"] = 0.17,
        ["weapon_p250"] = 0.15,
        ["weapon_deagle"] = 0.225,
        ["weapon_fiveseven"] = 0.15,
        ["weapon_elite"] = 0.12,
        ["weapon_tec9"] = 0.12,
        ["weapon_cz75a"] = 0.1,
        ["weapon_revolver"] = 0.5,
        ["weapon_taser"] = 0.15,
        ["weapon_mp7"] = 0.08,
        ["weapon_mp9"] = 0.07,
        ["weapon_bizon"] = 0.08,
        ["weapon_mac10"] = 0.075,
        ["weapon_ump45"] = 0.09,
        ["weapon_p90"] = 0.07,
        ["weapon_mp5sd"] = 0.08,
        ["weapon_famas"] = 0.09,
        ["weapon_galilar"] = 0.09,
        ["weapon_ak47"] = 0.1,
        ["weapon_m4a1"] = 0.09,
        ["weapon_m4a1_silencer"] = 0.1,
        ["weapon_ssg08"] = 1.25,
        ["weapon_sg556"] = 0.09,
        ["weapon_aug"] = 0.09,
        ["weapon_awp"] = 1.463,
        ["weapon_scar20"] = 0.25,
        ["weapon_g3sg1"] = 0.25,
        ["weapon_nova"] = 0.88,
        ["weapon_xm1014"] = 0.35,
        ["weapon_sawedoff"] = 0.85,
        ["weapon_mag7"] = 0.85,
        ["weapon_m249"] = 0.08,
        ["weapon_negev"] = 0.075,
    };

    /// <summary>Default running speed when the weapon is unknown (knife speed, the CS2 maximum).</summary>
    public const double DefaultMaxSpeedUnitsPerSecond = 250d;

    // Maximum running speed (units/s) while the weapon is held (CS2 weapon data, "max player speed").
    private static readonly Dictionary<string, double> MaxSpeed = new(StringComparer.OrdinalIgnoreCase)
    {
        ["weapon_glock"] = 240, ["weapon_usp_silencer"] = 240, ["weapon_hkp2000"] = 240, ["weapon_p250"] = 240,
        ["weapon_fiveseven"] = 240, ["weapon_elite"] = 240, ["weapon_tec9"] = 240, ["weapon_cz75a"] = 240,
        ["weapon_deagle"] = 230, ["weapon_revolver"] = 220,
        ["weapon_mp9"] = 240, ["weapon_mac10"] = 240, ["weapon_mp7"] = 220, ["weapon_mp5sd"] = 235,
        ["weapon_ump45"] = 230, ["weapon_p90"] = 230, ["weapon_bizon"] = 240,
        ["weapon_famas"] = 220, ["weapon_galilar"] = 215, ["weapon_ak47"] = 215, ["weapon_m4a1"] = 225,
        ["weapon_m4a1_silencer"] = 225, ["weapon_sg556"] = 210, ["weapon_aug"] = 220,
        ["weapon_ssg08"] = 230, ["weapon_awp"] = 200, ["weapon_scar20"] = 215, ["weapon_g3sg1"] = 215,
        ["weapon_nova"] = 220, ["weapon_xm1014"] = 215, ["weapon_sawedoff"] = 210, ["weapon_mag7"] = 225,
        ["weapon_m249"] = 195, ["weapon_negev"] = 150
    };

    /// <summary>Maximum running speed with <paramref name="weapon"/> in hand (units/s); 250 when unknown.</summary>
    public static double GetMaxSpeedUnitsPerSecond(string? weapon)
    {
        if (string.IsNullOrWhiteSpace(weapon))
        {
            return DefaultMaxSpeedUnitsPerSecond;
        }

        var key = weapon.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase) ? weapon : "weapon_" + weapon;
        return MaxSpeed.TryGetValue(key, out var speed) ? speed : DefaultMaxSpeedUnitsPerSecond;
    }

    /// <summary>Minimum time between two shots of <paramref name="weapon"/>, or null when unknown.</summary>
    public static double? GetCycleTimeSeconds(string? weapon)
    {
        if (string.IsNullOrWhiteSpace(weapon))
        {
            return null;
        }

        var key = weapon.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase) ? weapon : "weapon_" + weapon;
        return CycleTimeSeconds.TryGetValue(key, out var seconds) ? seconds : null;
    }
}
