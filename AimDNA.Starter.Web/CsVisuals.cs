using System.Globalization;
using System.Text;

namespace AimDNA.Starter.Web;

/// <summary>
/// Drobne detale wizualne w stylu CS2: ikony końca rundy, odznaki multi-killi, kolory CS Rating,
/// rzadkość oceny i kursor z celownika gracza. Czyste funkcje, bez stanu (łatwe do testów).
/// </summary>
internal static class CsVisuals
{
    /// <summary>Kolory stron jak w HUD CS2.</summary>
    public const string CtColor = "#5d9cec";
    public const string TColor = "#e6b24a";

    public static (string Icon, string Label) EndReason(string? reason) => reason switch
    {
        "bomb" => ("ic-ui-bomb_c4", "Wybuch bomby"),
        "defuse" => ("ic-ui-defuser", "Rozbrojenie bomby"),
        "time" => ("ic-ui-clock", "Koniec czasu"),
        "elimination" => ("ic-ui-elimination", "Eliminacja drużyny"),
        _ => ("ic-ui-elimination", "Koniec rundy"),
    };

    /// <summary>3K / 4K / ACE (5 zabójstw) z kartą HUD kill_3–5 (ACE = as pik). Null poniżej trzech.</summary>
    public static (string Label, string Icon, string Css)? MultiKill(int kills) => kills switch
    {
        >= 5 => ("ACE", "icons/cs/hud/kill_5.svg", "mk-ace"),
        4 => ("4K", "icons/cs/hud/kill_4.svg", "mk-4k"),
        3 => ("3K", "icons/cs/hud/kill_3.svg", "mk-3k"),
        _ => null,
    };

    /// <summary>Progi kolorów CS Rating (Premier) jak w grze: szary &lt;5k … złoty 30k+.</summary>
    public static (string Tier, string Color, string Label) RatingTier(int rating) => rating switch
    {
        >= 30000 => ("gold", "#fed700", "30 000+"),
        >= 25000 => ("red", "#eb4b4b", "25 000–29 999"),
        >= 20000 => ("pink", "#e65fff", "20 000–24 999"),
        >= 15000 => ("purple", "#b06cff", "15 000–19 999"),
        >= 10000 => ("blue", "#4b69ff", "10 000–14 999"),
        >= 5000 => ("lightblue", "#6fb7ff", "5 000–9 999"),
        _ => ("gray", "#b0c3d9", "poniżej 5 000"),
    };

    private static readonly string[] CompetitiveRanks =
    {
        "Silver I", "Silver II", "Silver III", "Silver IV", "Silver Elite", "Silver Elite Master",
        "Gold Nova I", "Gold Nova II", "Gold Nova III", "Gold Nova Master",
        "Master Guardian I", "Master Guardian II", "Master Guardian Elite", "Distinguished Master Guardian",
        "Legendary Eagle", "Legendary Eagle Master", "Supreme Master First Class", "The Global Elite",
    };

    public static string? CompetitiveRankName(int rank) =>
        rank is >= 1 and <= 18 ? CompetitiveRanks[rank - 1] : null;

    /// <summary>Rating w zapisie z gry: duże tysiące, mniejsze setki ("12" + ",345").</summary>
    public static (string Thousands, string Small) SplitRating(int rating) =>
        rating >= 1000
            ? ((rating / 1000).ToString(CultureInfo.InvariantCulture), "," + (rating % 1000).ToString("000", CultureInfo.InvariantCulture))
            : (rating.ToString(CultureInfo.InvariantCulture), "");

    /// <summary>Rzadkość skrzynki z oceny 0–100 (progi uzgodnione z raportem tygodniowym). Nazwy klas uzgodnione z autorem (konsumencka … tajna, przedmiot specjalny), bez kontrabandy.</summary>
    public static (string Slug, string Name, string Color) Rarity(double score) => score switch
    {
        >= 90 => ("gold", "★ Przedmiot specjalny", "#e4ae39"),
        >= 80 => ("covert", "Klasa tajna", "#eb4b4b"),
        >= 70 => ("classified", "Klasa poufna", "#d32ce6"),
        >= 60 => ("restricted", "Klasa zastrzeżona", "#8847ff"),
        >= 50 => ("milspec", "Klasa wojskowa", "#4b69ff"),
        >= 40 => ("industrial", "Klasa przemysłowa", "#5e98d9"),
        _ => ("consumer", "Klasa konsumencka", "#b0c3d9"),
    };

    public static readonly (string Slug, string Name, string Color)[] RarityLadder =
    {
        Rarity(0), Rarity(45), Rarity(55), Rarity(65), Rarity(75), Rarity(85), Rarity(95),
    };

    /// <summary>
    /// Celownik gracza jako kursor CSS (data URI SVG, 48×48, hotspot w środku). Ta sama geometria co
    /// podgląd celownika na dashboardzie, tylko przycięta do środka, żeby była w skali ekranu.
    /// </summary>
    public static string CrosshairCursor(CrosshairViewDto? c)
    {
        if (c is null)
        {
            return "crosshair";
        }

        const double cx = 60, cy = 60, scale = 2.0, thicknessScale = 1.2;
        var gap = c.Gap * scale * 0.5 + 4;
        var length = Math.Max(c.Size, 0) * scale + 3;
        var thickness = Math.Max(c.Thickness, 0.3) * thicknessScale + 0.4;
        var outline = Math.Max(c.OutlineThickness, 0.6);
        var color = $"rgb({c.ColorR},{c.ColorG},{c.ColorB})";
        var opacity = c.UseAlpha ? Math.Max(0.55, Math.Clamp(c.Alpha, 0, 255) / 255d) : 1d;
        static string F(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);

        var svg = new StringBuilder();
        svg.Append("<svg xmlns='http://www.w3.org/2000/svg' width='48' height='48' viewBox='36 36 48 48'>");

        void Line(double x1, double y1, double x2, double y2)
        {
            svg.Append($"<line x1='{F(x1)}' y1='{F(y1)}' x2='{F(x2)}' y2='{F(y2)}' stroke='#000' stroke-opacity='0.6' stroke-width='{F(thickness + outline * 2)}'/>");
            svg.Append($"<line x1='{F(x1)}' y1='{F(y1)}' x2='{F(x2)}' y2='{F(y2)}' stroke='{color}' stroke-opacity='{F(opacity)}' stroke-width='{F(thickness)}'/>");
        }

        if (!c.TStyle)
        {
            Line(cx, cy - gap, cx, cy - gap - length);
        }

        Line(cx, cy + gap, cx, cy + gap + length);
        Line(cx - gap, cy, cx - gap - length, cy);
        Line(cx + gap, cy, cx + gap + length, cy);
        if (c.Dot)
        {
            var d = thickness + 1.2;
            svg.Append($"<rect x='{F(cx - d / 2)}' y='{F(cy - d / 2)}' width='{F(d)}' height='{F(d)}' fill='{color}' stroke='#000' stroke-opacity='0.6' stroke-width='{F(outline)}'/>");
        }

        svg.Append("</svg>");
        var encoded = Uri.EscapeDataString(svg.ToString());
        return $"url(\"data:image/svg+xml,{encoded}\") 24 24, crosshair";
    }
}
