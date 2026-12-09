namespace AimDNA.Starter;

/// <summary>Palette aligned with the AimDNA Web UI (dark + lime).</summary>
internal static class TrayPopupTheme
{
    public const int PopupWidth = 320;
    public const int CornerRadius = 16;
    public const int ButtonRadius = 12;

    public static readonly Color Background = Color.FromArgb(0x09, 0x0E, 0x0B);
    public static readonly Color Surface = Color.FromArgb(0x12, 0x1A, 0x15);
    public static readonly Color SurfaceAlt = Color.FromArgb(0x17, 0x20, 0x19);
    public static readonly Color Ghost = Color.FromArgb(0x1D, 0x28, 0x22);
    public static readonly Color Accent = Color.FromArgb(0xBF, 0xF2, 0x5A);
    public static readonly Color AccentDeep = Color.FromArgb(0x8B, 0xD1, 0x3A);
    public static readonly Color AccentInk = Color.FromArgb(0x12, 0x18, 0x0D);
    public static readonly Color Danger = Color.FromArgb(0xFF, 0x5D, 0x6C);
    public static readonly Color Success = Color.FromArgb(0xBF, 0xF2, 0x5A);
    public static readonly Color Text = Color.FromArgb(0xEE, 0xF4, 0xEE);
    public static readonly Color Muted = Color.FromArgb(0x8A, 0x99, 0x8F);
    public static readonly Color Divider = Color.FromArgb(0x2A, 0x36, 0x30);
    public static readonly Color ExitText = Color.FromArgb(0xFF, 0x8F, 0x8F);
    public static readonly Color LineStrong = Color.FromArgb(0x3A, 0x48, 0x40);

    public static Font TitleFont => new("Segoe UI Semibold", 12f, FontStyle.Bold);
    public static Font SubtitleFont => new("Segoe UI", 8f);
    public static Font BodyFont => new("Segoe UI", 9f);
    public static Font SmallFont => new("Segoe UI", 8.5f);
    public static Font StatValueFont => new("Segoe UI Semibold", 10f, FontStyle.Bold);
    public static Font StatCaptionFont => new("Segoe UI", 7.5f);
    public static Font SessionButtonFont => new("Segoe UI Semibold", 10f, FontStyle.Bold);
}
