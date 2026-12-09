namespace AimDNA.Ingest;

/// <summary>
/// Pixel crop of a 1024×1024 CS radar overview for Wingman playable area.
/// Coordinates are in radar-image pixels (same space as <c>(worldX - posX) / scale</c>).
/// </summary>
public sealed record WingmanCropRect(double X, double Y, double W, double H)
{
    public bool IsValid => W > 1 && H > 1;
}

/// <summary>World → cropped radar stage math mirrored by <c>dash.js</c>.</summary>
public static class WingmanRadarCrop
{
    public const double StageSize = 1024;

    public static (double Sx, double Sy) WorldToStage(
        double worldX,
        double worldY,
        double posX,
        double posY,
        double scale,
        WingmanCropRect? crop)
    {
        var px = (worldX - posX) / scale;
        var py = (posY - worldY) / scale;
        if (crop is null || !crop.IsValid)
        {
            return (px, py);
        }

        // Uniform cover (same as dash.js) — no anamorphic stretch when crop isn't square.
        var cover = Math.Max(StageSize / crop.W, StageSize / crop.H);
        var ox = (crop.X + crop.W / 2) * cover - StageSize / 2;
        var oy = (crop.Y + crop.H / 2) * cover - StageSize / 2;
        return (px * cover - ox, py * cover - oy);
    }
}
