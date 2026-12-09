using System.Globalization;
using System.Text.Json;

namespace AimDNA.Starter;

/// <summary>Tick ↔ QPC mapping produced by fusion (cal-shot anchor + median offset, nominal slope).</summary>
internal readonly record struct SyncTimeModel(int Tick0, long Qpc0, double QpcPerTick, long Frequency)
{
    public static SyncTimeModel FromFusion(Cs2FusionResult fused) =>
        new(fused.Tick0, fused.Qpc0, fused.QpcPerTick, fused.MouseStopwatchFrequency);

    public double TickAt(long qpc) => Tick0 + (qpc - Qpc0) / QpcPerTick;

    public double TickAtMs(double ms) => Tick0 + (ms * Frequency / 1000d - Qpc0) / QpcPerTick;

    public double MsAtQpc(long qpc) => qpc * 1000d / Frequency;

    public double MsAtTick(double tick) => (Qpc0 + (tick - Tick0) * QpcPerTick) * 1000d / Frequency;

    public double MsPerTick => QpcPerTick * 1000d / Frequency;
}

/// <summary>
/// CS2 crosshair cvars from the log header — local-player only: CS2 never networks another player's
/// crosshair settings in the demo, so this can only ever describe the recording machine's own player.
/// </summary>
internal sealed record CrosshairCvars(
    int Style,
    double Size,
    double Thickness,
    double Gap,
    bool GapUsesWeaponValue,
    int ColorIndex,
    int ColorR,
    int ColorG,
    int ColorB,
    double Alpha,
    bool UseAlpha,
    bool Dot,
    bool TStyle,
    double OutlineThickness)
{
    /// <summary>CS2's own out-of-the-box defaults — used only when a cvar line is missing entirely.</summary>
    public static CrosshairCvars Default { get; } = new(
        Style: 4, Size: 2d, Thickness: 0.5d, Gap: -2d, GapUsesWeaponValue: false,
        ColorIndex: 1, ColorR: 50, ColorG: 250, ColorB: 50,
        Alpha: 200d, UseAlpha: true, Dot: false, TStyle: false, OutlineThickness: 1d);

    internal static CrosshairCvars Read(Func<string, double?> read)
    {
        double? ReadBool(string name) => read(name);

        return new CrosshairCvars(
            Style: (int)(read("cl_crosshairstyle") ?? Default.Style),
            Size: read("cl_crosshairsize") ?? Default.Size,
            Thickness: read("cl_crosshairthickness") ?? Default.Thickness,
            Gap: read("cl_crosshairgap") ?? Default.Gap,
            GapUsesWeaponValue: (ReadBool("cl_crosshairgap_useweaponvalue") ?? 0) != 0,
            ColorIndex: (int)(read("cl_crosshaircolor") ?? Default.ColorIndex),
            ColorR: (int)(read("cl_crosshaircolor_r") ?? Default.ColorR),
            ColorG: (int)(read("cl_crosshaircolor_g") ?? Default.ColorG),
            ColorB: (int)(read("cl_crosshaircolor_b") ?? Default.ColorB),
            Alpha: read("cl_crosshairalpha") ?? Default.Alpha,
            UseAlpha: (ReadBool("cl_crosshairusealpha") ?? 1) != 0,
            Dot: (ReadBool("cl_crosshairdot") ?? 0) != 0,
            TStyle: (ReadBool("cl_crosshair_t") ?? 0) != 0,
            OutlineThickness: read("cl_crosshairoutlinethickness") ?? Default.OutlineThickness);
    }
}

/// <summary>CS2 mouse cvars from the log header: degrees per count = sensitivity × m_yaw (m_pitch).</summary>
internal sealed record MouseCvars(
    double Sensitivity, double MYaw, double MPitch, double ZoomSensitivityRatio, CrosshairCvars? Crosshair = null)
{
    public double YawDegPerCount => Sensitivity * MYaw;

    public double PitchDegPerCount => Sensitivity * MPitch;

    public static MouseCvars? FromMetadataJson(string? metadataJson)
    {
        if (string.IsNullOrWhiteSpace(metadataJson))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(metadataJson);
            if (!doc.RootElement.TryGetProperty("GameCvars", out var cvars) || cvars.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            double? Read(string name) =>
                cvars.TryGetProperty(name, out var v) && double.TryParse(v.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
                    ? d
                    : null;

            var sens = Read("sensitivity");
            if (sens is null)
            {
                return null;
            }

            // Older logs (recorded before crosshair capture was added) have no cl_crosshair* keys at all —
            // leave Crosshair null rather than silently presenting CS2's out-of-the-box defaults as real.
            var hasCrosshairData = cvars.EnumerateObject().Any(p => p.Name.StartsWith("cl_crosshair", StringComparison.OrdinalIgnoreCase));
            return new MouseCvars(
                sens.Value, Read("m_yaw") ?? 0.022, Read("m_pitch") ?? 0.022, Read("zoom_sensitivity_ratio") ?? 1d,
                hasCrosshairData ? CrosshairCvars.Read(Read) : null);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// One raw mouse report on the demo time axis. CS2 yaw grows to the left and pitch grows downwards,
/// so <c>DYawDeg = −dx·sens·m_yaw·ScopeFactor</c>, <c>DPitchDeg = +dy·sens·m_pitch·ScopeFactor</c>. The factor is 1 unless the
/// local player was scoped (see <see cref="ScopeModel"/>), so the degrees are always view degrees.
/// </summary>
internal readonly record struct MouseAngleSample(
    long Qpc, double Tick, double TimeMs, int Dx, int Dy, ushort Buttons, double DYawDeg, double DPitchDeg, double ScopeFactor = 1d);

/// <summary>Everything the Milestone B feature calculators need for one dem+log pair, loaded once.</summary>
internal sealed class MatchInputs
{
    public required Cs2DemoParseResult Demo { get; init; }
    public required Cs2FusionResult Fused { get; init; }
    public required SyncTimeModel Sync { get; init; }
    public required double TickRate { get; init; }
    public required int? DemoEndTick { get; init; }
    public required LocalPlayerIdentity Local { get; init; }
    public required IReadOnlyList<Cs2PlayerStateSample> LocalFrames { get; init; }
    public required IReadOnlyDictionary<int, IReadOnlyList<Cs2PlayerStateSample>> FramesByUserId { get; init; }
    public required IReadOnlyList<MouseAngleSample> Mouse { get; init; }
    public required IReadOnlyList<KeyboardFrame> Keyboard { get; init; }
    public required MouseCvars? Cvars { get; init; }
    public ScopeConfig Scope { get; init; } = ScopeConfig.Default;
    public required DisplayProfile Display { get; init; }
    public required string DisplaySource { get; init; }
    public required string? MouseMetadataJson { get; init; }
    /// <summary>Round starts of the live match, same selection as fusion (<c>RoundIndex</c> 1 = first entry).</summary>
    public required IReadOnlyList<int> LiveRoundStarts { get; init; }
    public required IReadOnlyDictionary<int, ulong> SteamIdByUserId { get; init; }

    private readonly Dictionary<int, PlayerTrack> _tracks = new();
    private PlayerTrack? _localTrack;

    public PlayerTrack LocalTrack => _localTrack ??= new PlayerTrack(LocalFrames);

    public PlayerTrack? TrackOf(int userId)
    {
        if (_tracks.TryGetValue(userId, out var track))
        {
            return track;
        }

        if (!FramesByUserId.TryGetValue(userId, out var frames))
        {
            return null;
        }

        return _tracks[userId] = new PlayerTrack(frames);
    }

    /// <summary>1-based live round containing <paramref name="tick"/>, or null before the first live round start.</summary>
    public int? RoundIndexAt(double tick)
    {
        var idx = 0;
        while (idx < LiveRoundStarts.Count && LiveRoundStarts[idx] <= tick)
        {
            idx++;
        }

        return idx == 0 ? null : idx;
    }

    /// <summary>Display profile of the local view in <paramref name="row"/>: narrowed to the zoom FOV while scoped.</summary>
    public DisplayProfile DisplayAt(TickRow row) =>
        ScopeModel.DisplayFor(Display, Scope, row.ActiveWeapon, row.IsScoped, row.ZoomLevel);

    public static MatchInputs Load(Cs2FusionResult fused, PairManifest? manifest = null, ScopeConfig? scope = null)
    {
        var demo = JsonSerializer.Deserialize<Cs2DemoParseResult>(File.ReadAllText(fused.ParsedDemoJsonPath))
                   ?? throw new InvalidOperationException("Could not load parsed demo JSON.");
        var log = MouseLogReader.Read(fused.MouseLogPath);
        var keyboard = Cs2FusionService.ReadKeyboardLog(fused.KeyboardLogPath);
        return Create(demo, fused, log.Frames, log.MetadataJson, keyboard, manifest?.Display, scope);
    }

    public static MatchInputs Create(
        Cs2DemoParseResult demo,
        Cs2FusionResult fused,
        IReadOnlyList<MouseFrame> mouseFrames,
        string? metadataJson,
        IReadOnlyList<KeyboardFrame> keyboard,
        DisplayProfile? manifestDisplay = null,
        ScopeConfig? scopeConfig = null)
    {
        var scope = scopeConfig ?? ScopeConfig.Default;
        var sync = SyncTimeModel.FromFusion(fused);
        var cvars = MouseCvars.FromMetadataJson(metadataJson);
        var (display, displaySource) = DisplayProfile.Resolve(manifestDisplay, metadataJson);
        var local = new LocalPlayerIdentity(fused.LocalPlayerUserId, fused.LocalPlayerSteamId, fused.LocalPlayerName);

        var samples = (demo.PlayerStateSamples ?? Array.Empty<Cs2PlayerStateSample>())
            .Where(s => s.Tick.HasValue)
            .OrderBy(s => s.Tick!.Value)
            .ToList();
        var byUser = samples
            .Where(s => s.UserId.HasValue)
            .GroupBy(s => s.UserId!.Value)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<Cs2PlayerStateSample>)g.ToList());

        var localFrames = samples.Where(s => local.Matches(s.UserId, s.SteamId)).ToList();
        var localTicks = localFrames.Select(f => f.Tick!.Value).ToArray();
        double ScopeFactorAt(double mappedTick)
        {
            var i = Array.BinarySearch(localTicks, TickTimeSeries.BucketOf(mappedTick));
            if (i < 0)
            {
                i = ~i - 1;
            }

            return i >= 0 && localFrames[i].IsAlive != false
                ? ScopeModel.SensitivityFactor(cvars, scope, localFrames[i].ActiveWeapon, localFrames[i].IsScoped, localFrames[i].ZoomLevel)
                : 1d;
        }

        var yawPerCount = cvars?.YawDegPerCount ?? 0d;
        var pitchPerCount = cvars?.PitchDegPerCount ?? 0d;
        var mouse = mouseFrames
            .OrderBy(f => f.TimestampQpc)
            .Select(f =>
            {
                var tick = sync.TickAt(f.TimestampQpc);
                var factor = localTicks.Length == 0 ? 1d : ScopeFactorAt(tick);
                return new MouseAngleSample(
                    f.TimestampQpc,
                    tick,
                    sync.MsAtQpc(f.TimestampQpc),
                    f.DeltaX,
                    f.DeltaY,
                    f.ButtonFlags,
                    -f.DeltaX * yawPerCount * factor,
                    f.DeltaY * pitchPerCount * factor,
                    factor);
            })
            .ToList();

        var demoEndTick = demo.PlaybackTicks ?? demo.TickCount;
        var liveRounds = Cs2FusionService.SelectLiveRoundStarts(
            (demo.RoundStartTicks ?? Array.Empty<int>()).OrderBy(t => t).ToList(),
            fused.SyncStartTick,
            demoEndTick,
            fused.DemoTickRate);
        var steamIds = (demo.Players ?? Array.Empty<Cs2DemoPlayer>())
            .Where(p => p.UserId.HasValue && p.SteamId is > 0)
            .GroupBy(p => p.UserId!.Value)
            .ToDictionary(g => g.Key, g => g.First().SteamId!.Value);

        return new MatchInputs
        {
            LiveRoundStarts = liveRounds,
            SteamIdByUserId = steamIds,
            Demo = demo,
            Fused = fused,
            Sync = sync,
            TickRate = fused.DemoTickRate,
            DemoEndTick = demoEndTick,
            Local = local,
            LocalFrames = localFrames,
            FramesByUserId = byUser,
            Mouse = mouse,
            Keyboard = keyboard.OrderBy(k => k.TimestampQpc).ToList(),
            Cvars = cvars,
            Scope = scope,
            Display = display,
            DisplaySource = displaySource,
            MouseMetadataJson = metadataJson
        };
    }

    /// <summary>Same match without mouse/keyboard: demo-only view when the sync model cannot be trusted.</summary>
    public MatchInputs WithoutInputLogs() => new()
    {
        Demo = Demo,
        Fused = Fused,
        Sync = Sync,
        TickRate = TickRate,
        DemoEndTick = DemoEndTick,
        Local = Local,
        LocalFrames = LocalFrames,
        FramesByUserId = FramesByUserId,
        Mouse = Array.Empty<MouseAngleSample>(),
        Keyboard = Array.Empty<KeyboardFrame>(),
        Cvars = Cvars,
        Scope = Scope,
        Display = Display,
        DisplaySource = DisplaySource,
        MouseMetadataJson = MouseMetadataJson,
        LiveRoundStarts = LiveRoundStarts,
        SteamIdByUserId = SteamIdByUserId
    };

    /// <summary>Live-match window used for features: sync start … demo end.</summary>
    public (int StartTick, int EndTick) LiveWindow =>
        (Fused.SyncStartTick, DemoEndTick ?? LocalFrames.LastOrDefault()?.Tick ?? Fused.SyncStartTick);
}
