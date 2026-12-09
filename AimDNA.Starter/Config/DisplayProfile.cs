using System.Text.Json;

namespace AimDNA.Starter;

/// <summary>
/// Game render resolution and how that image is shown on the monitor. Drives the FOV used by RT v2-FOV
/// and the angle → screen mapping. CS2 is Hor+: horizontal FOV is 90° at 4:3 and the vertical FOV is fixed
/// at 2·atan(0.75) ≈ 73.74° for every aspect, so only the render aspect (Width/Height) changes the visible
/// angles. Stretched / black bars only change where those angles land on the monitor.
/// </summary>
internal sealed record DisplayProfile
{
    public const string Native1920x1080 = "1920x1080 16:9";
    public const string Stretched1280x960 = "1280x960 4:3 stretched";
    public const string BlackBars1280x960 = "1280x960 4:3";
    public const string Custom = "custom";

    public static readonly IReadOnlyList<string> PresetNames = new[] { Native1920x1080, Stretched1280x960, BlackBars1280x960, Custom };

    /// <summary>Horizontal FOV CS2 defines for a 4:3 render (fov_cs_debug default).</summary>
    public const double BaseHorizontalFovDeg4By3 = 90d;

    public string Preset { get; init; } = Native1920x1080;

    /// <summary>Game render width in pixels (video settings resolution).</summary>
    public int Width { get; init; } = 1920;

    public int Height { get; init; } = 1080;

    /// <summary>True when a render narrower than the monitor is stretched to full monitor width (no black bars).</summary>
    public bool Stretched { get; init; }

    /// <summary>Physical monitor resolution; equals the render resolution for native modes.</summary>
    public int MonitorWidth { get; init; } = 1920;

    public int MonitorHeight { get; init; } = 1080;

    public double GameAspect => (double)Width / Height;

    public double MonitorAspect => (double)MonitorWidth / MonitorHeight;

    /// <summary>
    /// Horizontal FOV the game defines for a 4:3 render of the current view. 90° unscoped; a scope replaces it with the
    /// weapon's zoom FOV (see <see cref="ScopeModel"/>), and the same Hor+ rule then yields the scoped FOV for this aspect.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double BaseFovDeg { get; init; } = BaseHorizontalFovDeg4By3;

    public DisplayProfile WithBaseFov(double baseFovDeg) => this with { BaseFovDeg = baseFovDeg };

    public double HorizontalFovDeg => RadToDeg(2d * Math.Atan(Math.Tan(DegToRad(BaseFovDeg / 2d)) * GameAspect / (4d / 3d)));

    public double VerticalFovDeg => RadToDeg(2d * Math.Atan(Math.Tan(DegToRad(HorizontalFovDeg / 2d)) / GameAspect));

    /// <summary>Fraction of monitor width / height covered by the game image (1 = full).</summary>
    public (double Width, double Height) ImageFractionOfMonitor
    {
        get
        {
            if (Stretched || Math.Abs(GameAspect - MonitorAspect) < 1e-6)
            {
                return (1d, 1d);
            }

            return GameAspect < MonitorAspect
                ? (GameAspect / MonitorAspect, 1d)
                : (1d, MonitorAspect / GameAspect);
        }
    }

    public static DisplayProfile Default { get; } = FromPreset(Native1920x1080);

    public static DisplayProfile FromPreset(string preset) => preset switch
    {
        Native1920x1080 => new DisplayProfile { Preset = Native1920x1080 },
        Stretched1280x960 => new DisplayProfile
        {
            Preset = Stretched1280x960, Width = 1280, Height = 960, Stretched = true, MonitorWidth = 1920, MonitorHeight = 1080
        },
        BlackBars1280x960 => new DisplayProfile
        {
            Preset = BlackBars1280x960, Width = 1280, Height = 960, Stretched = false, MonitorWidth = 1920, MonitorHeight = 1080
        },
        _ => throw new ArgumentException($"Unknown display preset: {preset}", nameof(preset))
    };

    public static DisplayProfile CreateCustom(int width, int height, bool stretched, int monitorWidth, int monitorHeight)
    {
        var profile = new DisplayProfile
        {
            Preset = Custom, Width = width, Height = height, Stretched = stretched,
            MonitorWidth = monitorWidth, MonitorHeight = monitorHeight
        };
        profile.Validate();
        return profile;
    }

    public void Validate()
    {
        if (Width < 320 || Height < 200 || MonitorWidth < 320 || MonitorHeight < 200)
        {
            throw new ArgumentException("Resolution must be at least 320x200.");
        }
    }

    /// <summary>
    /// Maps a view-space direction to monitor coordinates. <paramref name="tanRight"/> = right/forward,
    /// <paramref name="tanUp"/> = up/forward. Returns offsets from the screen centre in monitor pixels
    /// (right and up positive) and whether the direction is inside the rendered frustum.
    /// </summary>
    public (double OffsetXPx, double OffsetYPx, bool InFov) ProjectToMonitor(double tanRight, double tanUp)
    {
        var nx = tanRight / Math.Tan(DegToRad(HorizontalFovDeg / 2d));
        var ny = tanUp / Math.Tan(DegToRad(VerticalFovDeg / 2d));
        var (fw, fh) = ImageFractionOfMonitor;
        const double edgeTolerance = 1e-9;
        var inFov = Math.Abs(nx) <= 1d + edgeTolerance && Math.Abs(ny) <= 1d + edgeTolerance;
        return (nx * fw * MonitorWidth / 2d, ny * fh * MonitorHeight / 2d, inFov);
    }

    public string Describe() =>
        $"{Width}x{Height}{(Stretched ? " stretched" : "")} on {MonitorWidth}x{MonitorHeight} → FOV {HorizontalFovDeg:F2}°×{VerticalFovDeg:F2}°";

    /// <summary>Reads <c>Display</c> from a MYSZ v4 metadata JSON header; null when absent (older logs).</summary>
    public static DisplayProfile? FromMetadataJson(string? metadataJson)
    {
        if (string.IsNullOrWhiteSpace(metadataJson))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(metadataJson);
            return doc.RootElement.TryGetProperty("Display", out var display) && display.ValueKind == JsonValueKind.Object
                ? display.Deserialize<DisplayProfile>()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Manifest wins over the log header; the 16:9 default is used (and reported) for older sessions.</summary>
    public static (DisplayProfile Profile, string Source) Resolve(DisplayProfile? fromManifest, string? mouseMetadataJson)
    {
        if (fromManifest is not null)
        {
            return (fromManifest, "manifest");
        }

        var fromLog = FromMetadataJson(mouseMetadataJson);
        return fromLog is not null ? (fromLog, "mouse_log_metadata") : (Default, "default");
    }

    private static double DegToRad(double deg) => deg * Math.PI / 180d;

    private static double RadToDeg(double rad) => rad * 180d / Math.PI;
}
