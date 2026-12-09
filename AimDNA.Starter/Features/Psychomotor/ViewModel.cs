namespace AimDNA.Starter;

/// <summary>
/// Continuous local view on the mouse time axis: series row (demo frame + mouse) plus the raw reports mapped
/// after the row's coverage. A mouse-mapped tick τ corresponds to demo tick τ − <see cref="TickTimeSeries.BucketOffsetTicks"/>.
/// </summary>
internal sealed class ViewModel
{
    private readonly TickTimeSeries _series;
    private readonly double[] _mouseTicks;
    private readonly double[] _cumYaw;
    private readonly double[] _cumPitch;

    public ViewModel(MatchInputs inputs, TickTimeSeries series)
    {
        _series = series;
        _mouseTicks = inputs.Mouse.Select(m => m.Tick).ToArray();
        _cumYaw = Prefix(inputs.Mouse.Select(m => m.DYawDeg));
        _cumPitch = Prefix(inputs.Mouse.Select(m => m.DPitchDeg));
    }

    public TickTimeSeries Series => _series;

    public static double DemoTickOf(double mouseTick) => mouseTick - TickTimeSeries.BucketOffsetTicks;

    /// <summary>Row of the demo tick that a mouse-mapped tick falls into (for alive/scoped/frozen flags).</summary>
    public TickRow? RowAtMouseTick(double mouseTick) => _series.At(TickTimeSeries.BucketOf(mouseTick));

    public (double Yaw, double Pitch, TickRow Row)? ViewAtMouseTick(double mouseTick)
    {
        var demoTick = DemoTickOf(mouseTick);
        var row = _series.At((int)Math.Floor(demoTick));
        var yaw = row?.MouseYaw ?? row?.Yaw;
        var pitch = row?.MousePitch ?? row?.Pitch;
        if (row is null || yaw is null || pitch is null)
        {
            return null;
        }

        var coveredTo = row.Tick + TickTimeSeries.BucketOffsetTicks;
        var lo = Upper(coveredTo);
        var hi = Upper(mouseTick);
        var extraYaw = hi > lo && !row.ViewFrozen ? _cumYaw[hi] - _cumYaw[lo] : 0d;
        var extraPitch = hi > lo && !row.ViewFrozen ? _cumPitch[hi] - _cumPitch[lo] : 0d;
        return (AngleMath.WrapDeg(yaw.Value + extraYaw), Math.Clamp(pitch.Value + extraPitch, -89d, 89d), row);
    }

    private int Upper(double x)
    {
        int lo = 0, hi = _mouseTicks.Length;
        while (lo < hi)
        {
            var mid = (lo + hi) >> 1;
            if (_mouseTicks[mid] <= x)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    private static double[] Prefix(IEnumerable<double> values)
    {
        var list = new List<double> { 0d };
        var acc = 0d;
        foreach (var v in values)
        {
            acc += v;
            list.Add(acc);
        }

        return list.ToArray();
    }
}
