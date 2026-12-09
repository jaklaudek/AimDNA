namespace AimDNA.Starter;

internal readonly record struct Vec3(double X, double Y, double Z)
{
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    public double Dot(Vec3 o) => X * o.X + Y * o.Y + Z * o.Z;

    public double Length => Math.Sqrt(Dot(this));
}

/// <summary>
/// Where a world point lies relative to the view. <c>TanRight/TanUp</c> are view-space tangents
/// (right/forward, up/forward); <c>U/V</c> are normalised image coordinates (±1 = edge of the game image).
/// </summary>
internal readonly record struct ViewProjection(
    double Forward,
    double TanRight,
    double TanUp,
    double U,
    double V,
    bool InFov,
    double AngleOffAxisDeg,
    double YawOffsetDeg,
    double PitchOffsetDeg)
{
    /// <summary>≤ 0 inside the FOV; distance outside the image edge in normalised units (∞ behind the camera).</summary>
    public double Margin => Forward > 0 ? Math.Max(Math.Abs(U), Math.Abs(V)) - 1d : double.PositiveInfinity;
}

/// <summary>
/// CS2 view basis (Source convention): pitch &gt; 0 looks down, yaw &gt; 0 turns left (counter-clockwise from +X).
/// forward = (cos p cos y, cos p sin y, −sin p), right = (sin y, −cos y, 0), up = (sin p cos y, sin p sin y, cos p).
/// </summary>
internal static class FovGeometry
{
    private const double Deg = Math.PI / 180d;
    private const double EdgeTolerance = 1e-9;

    public static (Vec3 Forward, Vec3 Right, Vec3 Up) Basis(double pitchDeg, double yawDeg)
    {
        double p = pitchDeg * Deg, y = yawDeg * Deg;
        return (
            new Vec3(Math.Cos(p) * Math.Cos(y), Math.Cos(p) * Math.Sin(y), -Math.Sin(p)),
            new Vec3(Math.Sin(y), -Math.Cos(y), 0),
            new Vec3(Math.Sin(p) * Math.Cos(y), Math.Sin(p) * Math.Sin(y), Math.Cos(p)));
    }

    public static ViewProjection Project(Vec3 eye, double pitchDeg, double yawDeg, Vec3 target, DisplayProfile display)
    {
        var (f, r, u) = Basis(pitchDeg, yawDeg);
        var d = target - eye;
        var fwd = d.Dot(f);
        var right = d.Dot(r);
        var up = d.Dot(u);
        var len = d.Length;
        var angle = len > 0 ? Math.Acos(Math.Clamp(fwd / len, -1d, 1d)) / Deg : 0d;
        var yawOff = Math.Atan2(right, fwd) / Deg;
        var pitchOff = Math.Atan2(up, Math.Sqrt(fwd * fwd + right * right)) / Deg;
        if (fwd <= 0)
        {
            return new ViewProjection(fwd, double.NaN, double.NaN, double.NaN, double.NaN, false, angle, yawOff, pitchOff);
        }

        var tanR = right / fwd;
        var tanU = up / fwd;
        var uN = tanR / Math.Tan(display.HorizontalFovDeg * Deg / 2d);
        var vN = tanU / Math.Tan(display.VerticalFovDeg * Deg / 2d);
        var inFov = Math.Abs(uN) <= 1d + EdgeTolerance && Math.Abs(vN) <= 1d + EdgeTolerance;
        return new ViewProjection(fwd, tanR, tanU, uN, vN, inFov, angle, yawOff, pitchOff);
    }

    public static double EyeHeight(bool? ducking, EyeHeightConfig config) =>
        ducking == true ? config.DuckingUnits : config.StandingUnits;
}

internal sealed record PlayerPose(
    double Tick,
    Vec3 Origin,
    double? Pitch,
    double? Yaw,
    bool? IsDucking,
    bool? IsAlive,
    bool? IsScoped,
    string? ActiveWeapon,
    IReadOnlyList<int>? SpottedEnemyUserIds,
    string? TeamSide)
{
    public Vec3 Eye(EyeHeightConfig config) => Origin with { Z = Origin.Z + FovGeometry.EyeHeight(IsDucking, config) };
}

/// <summary>One player's demo frames with linear interpolation (positions, shortest-arc angles) between them.</summary>
internal sealed class PlayerTrack
{
    private readonly IReadOnlyList<Cs2PlayerStateSample> _frames;
    private readonly int[] _ticks;

    public PlayerTrack(IReadOnlyList<Cs2PlayerStateSample> framesSortedByTick)
    {
        _frames = framesSortedByTick.Where(f => f.Tick.HasValue && f.X.HasValue && f.Y.HasValue && f.Z.HasValue).ToList();
        _ticks = _frames.Select(f => f.Tick!.Value).ToArray();
    }

    public int Count => _frames.Count;

    /// <summary>Latest frame at or before <paramref name="tick"/> (discrete state).</summary>
    public Cs2PlayerStateSample? FrameAtOrBefore(double tick)
    {
        var i = IndexAtOrBefore(tick);
        return i >= 0 ? _frames[i] : null;
    }

    public PlayerPose? At(double tick)
    {
        var i = IndexAtOrBefore(tick);
        if (i < 0)
        {
            return null;
        }

        var f0 = _frames[i];
        if (f0.Tick == tick || i + 1 >= _frames.Count)
        {
            return f0.Tick == tick ? Pose(tick, f0, f0, 0) : null;
        }

        var f1 = _frames[i + 1];
        var span = f1.Tick!.Value - f0.Tick!.Value;
        if (span > TickTimeSeries.MaxInterpolationGapTicks)
        {
            return null;
        }

        return Pose(tick, f0, f1, (tick - f0.Tick.Value) / span);
    }

    private int IndexAtOrBefore(double tick)
    {
        int lo = 0, hi = _ticks.Length - 1, ans = -1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >> 1;
            if (_ticks[mid] <= tick)
            {
                ans = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return ans;
    }

    private static PlayerPose Pose(double tick, Cs2PlayerStateSample a, Cs2PlayerStateSample b, double t) =>
        new(
            tick,
            new Vec3(
                a.X!.Value + (b.X!.Value - a.X.Value) * t,
                a.Y!.Value + (b.Y!.Value - a.Y.Value) * t,
                a.Z!.Value + (b.Z!.Value - a.Z.Value) * t),
            a.Pitch.HasValue && b.Pitch.HasValue ? a.Pitch + (b.Pitch - a.Pitch) * t : a.Pitch,
            a.Yaw.HasValue && b.Yaw.HasValue ? AngleMath.WrapDeg(AngleMath.LerpDeg(a.Yaw.Value, b.Yaw.Value, t)) : a.Yaw,
            a.IsDucking,
            a.IsAlive,
            a.IsScoped,
            a.ActiveWeapon,
            a.SpottedEnemyUserIds,
            a.TeamSide);
}
