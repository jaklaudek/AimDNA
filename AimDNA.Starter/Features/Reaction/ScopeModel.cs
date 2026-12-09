namespace AimDNA.Starter;

/// <summary>Zoom FOVs of one scoped weapon (CS2 base FOV, i.e. horizontal FOV of a 4:3 render, like the unscoped 90°).</summary>
internal sealed record ScopeWeaponConfig(string Weapon, double Zoom1FovDeg, double? Zoom2FovDeg = null);

/// <summary>
/// Scope handling for FOV-based RT and mouse-derived metrics. While scoped the game narrows the FOV to the weapon's zoom
/// FOV and scales the angular mouse sensitivity, so (a) the "enemy in view" test must use the zoom FOV and (b) mouse
/// counts must be converted to view degrees with the scoped sensitivity.
/// </summary>
internal sealed record ScopeConfig
{
    public static readonly IReadOnlyList<ScopeWeaponConfig> DefaultWeapons = new ScopeWeaponConfig[]
    {
        new("weapon_awp", 40d, 10d),
        new("weapon_ssg08", 40d, 15d),
        new("weapon_scar20", 40d, 15d),
        new("weapon_g3sg1", 40d, 15d),
        new("weapon_aug", 45d),
        new("weapon_sg556", 55d)
    };

    public const string LinearScaling = "linear";
    public const string TangentScaling = "tan";

    public IReadOnlyList<ScopeWeaponConfig> Weapons { get; init; } = DefaultWeapons;

    /// <summary>FOV the zoom FOV is compared with when scaling the sensitivity (unscoped base FOV).</summary>
    public double SensitivityReferenceFovDeg { get; init; } = 90d;

    /// <summary>
    /// <c>linear</c>: factor = zoom_sensitivity_ratio × zoomFov / reference (Source engine rule);
    /// <c>tan</c>: factor = zoom_sensitivity_ratio × tan(zoomFov/2) / tan(reference/2).
    /// Checked against the demo yaw in <see cref="ViewAngleValidationReport.ScopeCalibration"/>.
    /// </summary>
    public string SensitivityScaling { get; init; } = LinearScaling;

    public static ScopeConfig Default { get; } = new();

    public void Validate(List<string> errors)
    {
        if (Weapons.Any(w => w.Zoom1FovDeg is <= 0 or >= 90 || w.Zoom2FovDeg is <= 0 or >= 90))
        {
            errors.Add("Scope: zoom FOVs must be within (0, 90).");
        }

        if (SensitivityReferenceFovDeg <= 0 || SensitivityScaling is not (LinearScaling or TangentScaling))
        {
            errors.Add("Scope: SensitivityReferenceFovDeg > 0, SensitivityScaling = linear | tan.");
        }
    }
}

internal static class ScopeModel
{
    /// <summary>Zoom FOV (4:3 base degrees) for a scoped weapon, or null when the weapon has no known scope.</summary>
    public static double? ZoomFovDeg(ScopeConfig config, string? weapon, int? zoomLevel)
    {
        if (string.IsNullOrWhiteSpace(weapon))
        {
            return null;
        }

        var key = weapon.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase) ? weapon : "weapon_" + weapon;
        var w = config.Weapons.FirstOrDefault(x => string.Equals(x.Weapon, key, StringComparison.OrdinalIgnoreCase));
        if (w is null)
        {
            return null;
        }

        return zoomLevel is >= 2 && w.Zoom2FovDeg.HasValue ? w.Zoom2FovDeg : w.Zoom1FovDeg;
    }

    /// <summary>Display profile of the current view: the session profile, narrowed to the zoom FOV while scoped.</summary>
    public static DisplayProfile DisplayFor(DisplayProfile display, ScopeConfig config, string? weapon, bool? scoped, int? zoomLevel) =>
        scoped == true && ZoomFovDeg(config, weapon, zoomLevel) is double fov ? display.WithBaseFov(fov) : display;

    /// <summary>Multiplier of the unscoped degrees-per-count while scoped (1 when not scoped or the weapon is unknown).</summary>
    public static double SensitivityFactor(MouseCvars? cvars, ScopeConfig config, string? weapon, bool? scoped, int? zoomLevel)
    {
        if (scoped != true || ZoomFovDeg(config, weapon, zoomLevel) is not double fov)
        {
            return 1d;
        }

        var ratio = cvars?.ZoomSensitivityRatio ?? 1d;
        var scale = config.SensitivityScaling == ScopeConfig.TangentScaling
            ? Math.Tan(fov * Math.PI / 360d) / Math.Tan(config.SensitivityReferenceFovDeg * Math.PI / 360d)
            : fov / config.SensitivityReferenceFovDeg;
        return ratio * scale;
    }
}
