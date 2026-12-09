using System.Globalization;
using System.Text;

namespace AimDNA.Starter;

internal static class AngleMath
{
    /// <summary>Wraps an angle difference into (−180, 180].</summary>
    public static double WrapDeg(double deg)
    {
        var r = deg % 360d;
        if (r > 180d)
        {
            r -= 360d;
        }
        else if (r <= -180d)
        {
            r += 360d;
        }

        return r;
    }

    /// <summary>Shortest-arc linear interpolation of an angle in degrees.</summary>
    public static double LerpDeg(double a, double b, double t) => a + WrapDeg(b - a) * t;
}

/// <summary>
/// One demo tick of the live match. Mouse columns aggregate raw reports whose mapped tick lies in (Tick−1, Tick]
/// (ceil bucket). Demo columns are linearly interpolated between local-player frames (every 4 ticks in CS2
/// client demos); discrete columns come from the latest frame ≤ Tick.
/// </summary>
internal sealed record TickRow(
    int Tick,
    double TimeMs,
    int MouseReports,
    int SumDx,
    int SumDy,
    double DYawDeg,
    double DPitchDeg,
    int LeftDowns,
    int RightDowns,
    int KeyDowns,
    int KeyUps,
    bool IsDemoFrame,
    double? Yaw,
    double? Pitch,
    double? MouseYaw,
    double? MousePitch,
    double? X,
    double? Y,
    double? Z,
    double? Speed2D,
    bool? IsAlive,
    bool? IsScoped,
    bool? IsDucking,
    string? ActiveWeapon,
    int SpottedEnemyCount,
    bool ViewFrozen,
    int? ZoomLevel = null);

internal sealed record TickSeriesSummary(
    int StartTick,
    int EndTick,
    int RowCount,
    int DemoFrameRows,
    int InterpolatedRows,
    int MouseReportsTotal,
    int MouseReportsInWindow,
    int MouseReportsBeforeWindow,
    int MouseReportsAfterWindow,
    long SumDxInWindow,
    long SumDyInWindow,
    int LeftDownsInWindow,
    int KeyDownsInWindow,
    int MaxInterpolationGapTicks);

internal sealed class TickTimeSeries
{
    /// <summary>Frames further apart than this are not interpolated (continuous columns become null).</summary>
    public const int MaxInterpolationGapTicks = 8;

    /// <summary>
    /// Row N aggregates mouse reports mapped into (N − 1 + offset, N + offset]. The demo view angle at tick N
    /// reflects mouse input up to about one tick after N on the shot-anchored sync axis (lag scan on v2–v4:
    /// best −10…−16 ms), see DECISIONS.md.
    /// </summary>
    public const double BucketOffsetTicks = 1d;

    public required IReadOnlyList<TickRow> Rows { get; init; }
    public required TickSeriesSummary Summary { get; init; }

    public TickRow? At(int tick)
    {
        if (Rows.Count == 0)
        {
            return null;
        }

        var i = tick - Rows[0].Tick;
        return i >= 0 && i < Rows.Count ? Rows[i] : null;
    }

    public static TickTimeSeries Build(MatchInputs inputs) =>
        Build(inputs, inputs.LiveWindow.StartTick, inputs.LiveWindow.EndTick);

    public static TickTimeSeries Build(MatchInputs inputs, int startTick, int endTick)
    {
        if (endTick < startTick)
        {
            endTick = startTick;
        }

        var n = endTick - startTick + 1;
        var reports = new int[n];
        var dx = new int[n];
        var dy = new int[n];
        var dYaw = new double[n];
        var dPitch = new double[n];
        var left = new int[n];
        var right = new int[n];
        var keyDown = new int[n];
        var keyUp = new int[n];
        int before = 0, after = 0;

        foreach (var m in inputs.Mouse)
        {
            var bucket = BucketOf(m.Tick);
            if (bucket < startTick)
            {
                before++;
                continue;
            }

            if (bucket > endTick)
            {
                after++;
                continue;
            }

            var i = bucket - startTick;
            reports[i]++;
            dx[i] += m.Dx;
            dy[i] += m.Dy;
            dYaw[i] += m.DYawDeg;
            dPitch[i] += m.DPitchDeg;
            if ((m.Buttons & RawInputInterop.RI_MOUSE_LEFT_BUTTON_DOWN) != 0)
            {
                left[i]++;
            }

            if ((m.Buttons & RawInputInterop.RI_MOUSE_RIGHT_BUTTON_DOWN) != 0)
            {
                right[i]++;
            }
        }

        foreach (var k in inputs.Keyboard)
        {
            var bucket = BucketOf(inputs.Sync.TickAt(k.TimestampQpc));
            if (bucket < startTick || bucket > endTick)
            {
                continue;
            }

            if (k.State == 1)
            {
                keyDown[bucket - startTick]++;
            }
            else
            {
                keyUp[bucket - startTick]++;
            }
        }

        var frames = inputs.LocalFrames;
        var rows = new List<TickRow>(n);
        var fi = -1;
        int frameRows = 0, interpRows = 0;
        double? pinnedYaw = null, pinnedPitch = null;
        var frozenInterval = false;
        for (var t = startTick; t <= endTick; t++)
        {
            while (fi + 1 < frames.Count && frames[fi + 1].Tick!.Value <= t)
            {
                fi++;
            }

            var i = t - startTick;
            var f0 = fi >= 0 ? frames[fi] : null;
            var f1 = fi + 1 < frames.Count ? frames[fi + 1] : null;
            var isFrame = f0 is not null && f0.Tick == t;

            double? yaw = null, pitch = null, x = null, y = null, z = null, speed = null;
            if (isFrame)
            {
                (yaw, pitch, x, y, z, speed) = (f0!.Yaw, f0.Pitch, f0.X, f0.Y, f0.Z, Speed(f0));
                frameRows++;
                pinnedYaw = f0.Yaw;
                pinnedPitch = f0.Pitch;
                frozenInterval = f1 is not null && IsFrozenView(f0, f1, dYaw, dPitch, startTick, endTick);
            }
            else if (f0 is not null && f1 is not null && f1.Tick!.Value - f0.Tick!.Value <= MaxInterpolationGapTicks)
            {
                var a = (t - f0.Tick!.Value) / (double)(f1.Tick!.Value - f0.Tick.Value);
                yaw = LerpAngle(f0.Yaw, f1.Yaw, a);
                pitch = Lerp(f0.Pitch, f1.Pitch, a);
                x = Lerp(f0.X, f1.X, a);
                y = Lerp(f0.Y, f1.Y, a);
                z = Lerp(f0.Z, f1.Z, a);
                speed = Lerp(Speed(f0), Speed(f1), a);
                interpRows++;
            }
            else
            {
                pinnedYaw = null;
                pinnedPitch = null;
                frozenInterval = false;
            }

            if (!isFrame && pinnedYaw.HasValue && !frozenInterval)
            {
                pinnedYaw = AngleMath.WrapDeg(pinnedYaw.Value + dYaw[i]);
            }

            if (!isFrame && pinnedPitch.HasValue && !frozenInterval)
            {
                pinnedPitch = Math.Clamp(pinnedPitch.Value + dPitch[i], -89d, 89d);
            }

            rows.Add(new TickRow(
                t,
                inputs.Sync.MsAtTick(t),
                reports[i],
                dx[i],
                dy[i],
                dYaw[i],
                dPitch[i],
                left[i],
                right[i],
                keyDown[i],
                keyUp[i],
                isFrame,
                yaw,
                pitch,
                pinnedYaw,
                pinnedPitch,
                x,
                y,
                z,
                speed,
                f0?.IsAlive,
                f0?.IsScoped,
                f0?.IsDucking,
                f0?.ActiveWeapon,
                f0?.SpottedEnemyUserIds?.Count ?? 0,
                frozenInterval,
                f0?.IsScoped == true ? f0.ZoomLevel : null));
        }

        var summary = new TickSeriesSummary(
            startTick,
            endTick,
            rows.Count,
            frameRows,
            interpRows,
            inputs.Mouse.Count,
            reports.Sum(),
            before,
            after,
            dx.Sum(v => (long)v),
            dy.Sum(v => (long)v),
            left.Sum(),
            keyDown.Sum(),
            MaxInterpolationGapTicks);

        return new TickTimeSeries { Rows = rows, Summary = summary };
    }

    /// <summary>
    /// Demo view unchanged across the frame interval while the mouse moved ≥ <see cref="ViewAngleValidation.FrozenViewMouseDeg"/>:
    /// the cursor belongs to a menu, so mouse input must not move the refined view.
    /// </summary>
    private static bool IsFrozenView(
        Cs2PlayerStateSample f0,
        Cs2PlayerStateSample f1,
        double[] dYaw,
        double[] dPitch,
        int startTick,
        int endTick)
    {
        int a = f0.Tick!.Value, b = f1.Tick!.Value;
        if (b - a > MaxInterpolationGapTicks || f0.Yaw != f1.Yaw || f0.Pitch != f1.Pitch)
        {
            return false;
        }

        double sy = 0, sp = 0;
        for (var t = Math.Max(a + 1, startTick); t <= Math.Min(b, endTick); t++)
        {
            sy += dYaw[t - startTick];
            sp += dPitch[t - startTick];
        }

        return Math.Abs(sy) + Math.Abs(sp) >= ViewAngleValidation.FrozenViewMouseDeg;
    }

    public static int BucketOf(double mappedTick) => (int)Math.Ceiling(mappedTick - BucketOffsetTicks);

    public void WriteCsv(string path)
    {
        var sb = new StringBuilder();
        sb.AppendLine("tick,time_ms,mouse_reports,sum_dx,sum_dy,dyaw_deg,dpitch_deg,left_downs,right_downs,key_downs,key_ups," +
                      "is_demo_frame,yaw,pitch,mouse_yaw,mouse_pitch,x,y,z,speed2d,is_alive,is_scoped,is_ducking,active_weapon,spotted_enemies,view_frozen,zoom_level");
        foreach (var r in Rows)
        {
            sb.Append(r.Tick).Append(',')
                .Append(F(r.TimeMs)).Append(',')
                .Append(r.MouseReports).Append(',')
                .Append(r.SumDx).Append(',')
                .Append(r.SumDy).Append(',')
                .Append(F(r.DYawDeg)).Append(',')
                .Append(F(r.DPitchDeg)).Append(',')
                .Append(r.LeftDowns).Append(',')
                .Append(r.RightDowns).Append(',')
                .Append(r.KeyDowns).Append(',')
                .Append(r.KeyUps).Append(',')
                .Append(r.IsDemoFrame ? 1 : 0).Append(',')
                .Append(F(r.Yaw)).Append(',')
                .Append(F(r.Pitch)).Append(',')
                .Append(F(r.MouseYaw)).Append(',')
                .Append(F(r.MousePitch)).Append(',')
                .Append(F(r.X)).Append(',')
                .Append(F(r.Y)).Append(',')
                .Append(F(r.Z)).Append(',')
                .Append(F(r.Speed2D)).Append(',')
                .Append(B(r.IsAlive)).Append(',')
                .Append(B(r.IsScoped)).Append(',')
                .Append(B(r.IsDucking)).Append(',')
                .Append(r.ActiveWeapon).Append(',')
                .Append(r.SpottedEnemyCount).Append(',')
                .Append(r.ViewFrozen ? 1 : 0).Append(',')
                .Append(r.ZoomLevel)
                .AppendLine();
        }

        File.WriteAllText(path, sb.ToString());
    }

    private static string F(double? v) => v?.ToString("0.####", CultureInfo.InvariantCulture) ?? string.Empty;

    private static string B(bool? v) => v is null ? string.Empty : v.Value ? "1" : "0";

    private static double? Speed(Cs2PlayerStateSample s) =>
        s.VelocityX is { } vx && s.VelocityY is { } vy ? Math.Sqrt(vx * vx + vy * vy) : null;

    private static double? Lerp(double? a, double? b, double t) =>
        a.HasValue && b.HasValue ? a.Value + (b.Value - a.Value) * t : a;

    private static double? LerpAngle(double? a, double? b, double t) =>
        a.HasValue && b.HasValue ? AngleMath.WrapDeg(AngleMath.LerpDeg(a.Value, b.Value, t)) : a;
}
