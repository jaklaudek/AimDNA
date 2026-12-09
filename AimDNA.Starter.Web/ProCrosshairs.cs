using System.Globalization;

namespace AimDNA.Starter.Web;

/// <summary>
/// CS2 crosshair cvar math shared between the local player's own crosshair (read from their config,
/// see <see cref="CrosshairCvarsJson"/>) and the built-in pro-player preset list below.
/// </summary>
internal static class CrosshairCommands
{
    /// <summary>cl_crosshaircolor 0–4 preset RGB; 5 = custom (cl_crosshaircolor_r/g/b).</summary>
    private static readonly (int R, int G, int B)[] PresetColors =
    {
        (255, 0, 0), (0, 255, 0), (255, 255, 0), (0, 0, 255), (0, 255, 255),
    };

    public static CrosshairViewDto Build(
        int style, double size, double thickness, double gap, bool gapUsesWeaponValue,
        int colorIndex, int colorR, int colorG, int colorB,
        double alpha, bool useAlpha, bool dot, bool tStyle, double outlineThickness)
    {
        var (r, g, b) = colorIndex is >= 0 and <= 4 ? PresetColors[colorIndex] : (colorR, colorG, colorB);
        var command = string.Create(CultureInfo.InvariantCulture, $$"""
            cl_crosshairstyle {{style}}; cl_crosshairsize {{size}}; cl_crosshairthickness {{thickness}}; cl_crosshairgap {{gap}}; cl_crosshairgap_useweaponvalue {{(gapUsesWeaponValue ? 1 : 0)}}; cl_crosshaircolor {{colorIndex}}; cl_crosshaircolor_r {{r}}; cl_crosshaircolor_g {{g}}; cl_crosshaircolor_b {{b}}; cl_crosshairalpha {{alpha}}; cl_crosshairusealpha {{(useAlpha ? 1 : 0)}}; cl_crosshairdot {{(dot ? 1 : 0)}}; cl_crosshair_t {{(tStyle ? 1 : 0)}}; cl_crosshairoutlinethickness {{outlineThickness}}
            """);

        return new CrosshairViewDto(style, size, thickness, gap, r, g, b, alpha, useAlpha, dot, tStyle, outlineThickness, command);
    }

    public static CrosshairViewDto FromJson(CrosshairCvarsJson c) =>
        Build(c.Style, c.Size, c.Thickness, c.Gap, c.GapUsesWeaponValue, c.ColorIndex, c.ColorR, c.ColorG, c.ColorB,
            c.Alpha, c.UseAlpha, c.Dot, c.TStyle, c.OutlineThickness);
}

/// <summary>
/// Small, hand-picked set of publicly cited pro-player crosshairs for the "skopiuj celownik pro gracza"
/// feature. These numbers come from general, widely-repeated community knowledge, NOT a live API —
/// pros retune their settings over time, so treat this as an approximate starting point, not a verified
/// snapshot of anyone's current config. Edit the list below to correct or extend it.
/// </summary>
internal static class ProCrosshairs
{
    public static IReadOnlyList<ProCrosshairPresetDto> All { get; } = new List<ProCrosshairPresetDto>
    {
        Preset("s1mple", "NAVI", size: 1, thickness: 1, gap: -3, colorIndex: 1, dot: false, tStyle: false, outline: 1),
        Preset("ZywOo", "Vitality", size: 1, thickness: 0.5, gap: -2, colorIndex: 4, dot: false, tStyle: false, outline: 1),
        Preset("NiKo", "G2", size: 1.5, thickness: 0.5, gap: -3, colorIndex: 1, dot: false, tStyle: true, outline: 1),
        Preset("device", "Astralis", size: 1, thickness: 1, gap: -2, colorIndex: 4, dot: false, tStyle: false, outline: 1),
        Preset("m0NESY", "Faze", size: 2, thickness: 0.5, gap: -3, colorIndex: 1, dot: false, tStyle: false, outline: 1),
        Preset("ropz", "Faze", size: 1.5, thickness: 0.5, gap: -2.5, colorIndex: 1, dot: false, tStyle: false, outline: 1),
        Preset("donk", "Spirit", size: 2, thickness: 1, gap: -2, colorIndex: 1, dot: true, tStyle: false, outline: 1),
        Preset("broky", "Faze", size: 1.5, thickness: 0.5, gap: -2, colorIndex: 1, dot: false, tStyle: false, outline: 1),
        Preset("Twistzz", "Faze", size: 1, thickness: 0.5, gap: -2, colorIndex: 1, dot: false, tStyle: false, outline: 1),
        Preset("EliGE", "Vitality", size: 2, thickness: 0.3, gap: -3, colorIndex: 1, dot: false, tStyle: false, outline: 1),
        Preset("sh1ro", "Cloud9", size: 1, thickness: 1, gap: -2, colorIndex: 1, dot: false, tStyle: false, outline: 1),
        Preset("Ax1Le", "Cloud9", size: 1.5, thickness: 0.5, gap: -3, colorIndex: 1, dot: false, tStyle: false, outline: 1),
        Preset("Perfecto", "Cloud9", size: 2, thickness: 0.5, gap: -2, colorIndex: 1, dot: true, tStyle: false, outline: 1),
        Preset("b1t", "NAVI", size: 1.5, thickness: 0.5, gap: -3, colorIndex: 1, dot: false, tStyle: false, outline: 1),
        Preset("huNter-", "G2", size: 2, thickness: 0.5, gap: -2.5, colorIndex: 1, dot: false, tStyle: false, outline: 1),
        Preset("Jame", "9INE", size: 1, thickness: 1, gap: -3, colorIndex: 0, dot: false, tStyle: false, outline: 1),
        Preset("electroNic", "NAVI", size: 1.5, thickness: 0.5, gap: -2, colorIndex: 1, dot: false, tStyle: false, outline: 1),
        Preset("FalleN", "Imperial", size: 2.5, thickness: 0.5, gap: -1, colorIndex: 1, dot: false, tStyle: false, outline: 1),
        Preset("coldzera", "Legacy", size: 2, thickness: 1, gap: -3, colorIndex: 1, dot: true, tStyle: false, outline: 1),
        Preset("kennyS", "—", size: 1, thickness: 1, gap: -4, colorIndex: 1, dot: false, tStyle: false, outline: 1),
        Preset("flusha", "—", size: 1.5, thickness: 0.5, gap: -2, colorIndex: 4, dot: false, tStyle: false, outline: 1),
    }.AsReadOnly();

    private static ProCrosshairPresetDto Preset(
        string player, string team, double size, double thickness, double gap, int colorIndex, bool dot, bool tStyle, double outline) =>
        new(player, team, CrosshairCommands.Build(
            style: 4, size: size, thickness: thickness, gap: gap, gapUsesWeaponValue: false,
            colorIndex: colorIndex, colorR: 50, colorG: 250, colorB: 50,
            alpha: 255, useAlpha: true, dot: dot, tStyle: tStyle, outlineThickness: outline));
}
