namespace AimDNA.Starter;

internal sealed record AxisAgreement(
    int Intervals,
    int MovingIntervals,
    double? Correlation,
    double? MedianAbsErrorDeg,
    double? MedianAbsErrorMovingDeg,
    double? P95AbsErrorMovingDeg,
    double? Gain);

internal sealed record LagScanPoint(double LagMs, double? YawCorrelation, double? YawMedianAbsErrorMovingDeg);

internal sealed record ViewAngleValidationReport(
    string Method,
    double? YawDegPerCount,
    double? PitchDegPerCount,
    int FramePairs,
    int UsedIntervals,
    int ExcludedGap,
    int ExcludedDeadOrMissing,
    int ExcludedScoped,
    int ExcludedNoMouseCoverage,
    int ExcludedOutlier,
    int ExcludedPitchClamp,
    int ExcludedViewFrozen,
    int ExcludedRoundStart,
    double BucketOffsetTicks,
    AxisAgreement Yaw,
    AxisAgreement Pitch,
    double BestLagMs,
    AxisAgreement YawAtBestLag,
    IReadOnlyList<LagScanPoint> LagScan,
    double MinCorrelation,
    double MaxMedianAbsErrorDeg,
    bool Passed,
    string Note,
    IReadOnlyList<ScopeCalibrationEntry>? ScopeCalibration = null);

/// <summary>
/// Scoped demo-frame intervals of one weapon / zoom level: demo yaw change vs the mouse yaw with the scope factor applied
/// (<see cref="Gain"/> ≈ 1 when the sensitivity model is right; <see cref="MeasuredFactor"/> = gain × applied factor
/// = demo degrees per unscoped mouse degree).
/// </summary>
internal sealed record ScopeCalibrationEntry(
    string Weapon,
    int ZoomLevel,
    double AppliedFactor,
    int Intervals,
    int MovingIntervals,
    double? Correlation,
    double? MedianAbsErrorMovingDeg,
    double? Gain,
    double? MeasuredFactor);

/// <summary>
/// B1: independent check of sync + mouse cvars that does not use shots. For consecutive local-player demo
/// frames (a, b] the yaw change in the demo is compared with Σ mouse yaw of reports mapped into (a, b].
/// Positive lag L means the demo reflects mouse input L ms later (mouse window shifted to (a−L, b−L]).
/// </summary>
internal static class ViewAngleValidation
{
    public const double MovingThresholdDeg = 0.5d;
    public const double MaxPlausibleFrameDeltaDeg = 90d;
    public const double PitchClampDeg = 88d;
    /// <summary>View frozen in the demo while the mouse moved this much: buy menu / scoreboard / console own the cursor.</summary>
    public const double FrozenViewMouseDeg = 1d;
    /// <summary>Respawn at round start teleports the view; frames this close to a round start are skipped.</summary>
    public const int RoundStartGuardTicks = 4;

    public static ViewAngleValidationReport Run(MatchInputs inputs, ViewValidationConfig config)
    {
        var (start, end) = inputs.LiveWindow;
        var frames = inputs.LocalFrames.Where(f => f.Tick >= start && f.Tick <= end).ToList();
        var mouseTicks = inputs.Mouse.Select(m => m.Tick).ToArray();
        var cumYaw = Prefix(inputs.Mouse.Select(m => m.DYawDeg));
        var cumPitch = Prefix(inputs.Mouse.Select(m => m.DPitchDeg));
        var firstMouse = mouseTicks.Length > 0 ? mouseTicks[0] : double.MaxValue;
        var lastMouse = mouseTicks.Length > 0 ? mouseTicks[^1] : double.MinValue;
        var msPerTick = inputs.Sync.MsPerTick;

        var roundStarts = (inputs.Demo.RoundStartTicks ?? Array.Empty<int>()).OrderBy(t => t).ToArray();
        var intervals = new List<(int A, int B, double DYaw, double DPitch, bool PitchOk)>();
        var scopedIntervals = new List<(int A, int B, double DYaw, string Weapon, int Level, double Factor)>();
        int gap = 0, dead = 0, scoped = 0, noMouse = 0, outlier = 0, pitchClamp = 0, frozen = 0, respawn = 0;
        for (var i = 1; i < frames.Count; i++)
        {
            var f0 = frames[i - 1];
            var f1 = frames[i];
            int a = f0.Tick!.Value, b = f1.Tick!.Value;
            if (b - a > TickTimeSeries.MaxInterpolationGapTicks)
            {
                gap++;
                continue;
            }

            if (f0.IsAlive != true || f1.IsAlive != true || f0.Yaw is null || f1.Yaw is null || f0.Pitch is null || f1.Pitch is null)
            {
                dead++;
                continue;
            }

            var scopedPair = f0.IsScoped == true || f1.IsScoped == true;
            if (scopedPair)
            {
                scoped++;
                var steady = f0.IsScoped == true && f1.IsScoped == true && f0.ActiveWeapon == f1.ActiveWeapon &&
                             f0.ZoomLevel == f1.ZoomLevel && f0.ActiveWeapon is not null;
                if (!steady)
                {
                    continue;
                }
            }

            var lagMarginTicks = config.LagScanMaxMs / msPerTick;
            if (a - lagMarginTicks < firstMouse || b + lagMarginTicks > lastMouse)
            {
                noMouse++;
                continue;
            }

            if (roundStarts.Any(r => r >= a - RoundStartGuardTicks && r <= b + RoundStartGuardTicks))
            {
                respawn++;
                continue;
            }

            var dYaw = AngleMath.WrapDeg(f1.Yaw.Value - f0.Yaw.Value);
            if (Math.Abs(dYaw) > MaxPlausibleFrameDeltaDeg)
            {
                outlier++;
                continue;
            }

            if (dYaw == 0 && f1.Pitch.Value == f0.Pitch.Value &&
                Math.Abs(MouseSum(mouseTicks, cumYaw, a, b, 0)) >= FrozenViewMouseDeg)
            {
                frozen++;
                continue;
            }

            var pitchOk = Math.Abs(f0.Pitch.Value) < PitchClampDeg && Math.Abs(f1.Pitch.Value) < PitchClampDeg;
            if (!pitchOk)
            {
                pitchClamp++;
            }

            if (scopedPair)
            {
                scopedIntervals.Add((a, b, dYaw, f0.ActiveWeapon!, f0.ZoomLevel ?? 1,
                    ScopeModel.SensitivityFactor(inputs.Cvars, inputs.Scope, f0.ActiveWeapon, true, f0.ZoomLevel)));
                continue;
            }

            intervals.Add((a, b, dYaw, f1.Pitch.Value - f0.Pitch.Value, pitchOk));
        }

        AxisAgreement Evaluate(double lagMs, bool pitch)
        {
            var lagTicks = lagMs / msPerTick;
            var demo = new List<double>();
            var mouse = new List<double>();
            foreach (var iv in intervals)
            {
                if (pitch && !iv.PitchOk)
                {
                    continue;
                }

                mouse.Add(MouseSum(mouseTicks, pitch ? cumPitch : cumYaw, iv.A, iv.B, lagTicks));
                demo.Add(pitch ? iv.DPitch : iv.DYaw);
            }

            return Agreement(mouse, demo);
        }

        var yaw0 = Evaluate(0, pitch: false);
        var pitch0 = Evaluate(0, pitch: true);
        var scan = new List<LagScanPoint>();
        var bestLag = 0d;
        var bestR = double.NegativeInfinity;
        AxisAgreement? bestYaw = null;
        var steps = (int)Math.Round(config.LagScanMaxMs / config.LagScanStepMs);
        for (var s = -steps; s <= steps; s++)
        {
            var lag = s * config.LagScanStepMs;
            var r = Evaluate(lag, pitch: false);
            scan.Add(new LagScanPoint(lag, r.Correlation, r.MedianAbsErrorMovingDeg));
            if (r.Correlation is { } c && c > bestR + 1e-12)
            {
                bestR = c;
                bestLag = lag;
                bestYaw = r;
            }
        }

        var calibration = scopedIntervals
            .GroupBy(iv => (iv.Weapon, iv.Level))
            .OrderBy(g => g.Key.Weapon, StringComparer.Ordinal).ThenBy(g => g.Key.Level)
            .Select(g =>
            {
                var mouseSums = g.Select(iv => MouseSum(mouseTicks, cumYaw, iv.A, iv.B, 0)).ToList();
                var agreement = Agreement(mouseSums, g.Select(iv => iv.DYaw).ToList());
                var factor = g.First().Factor;
                return new ScopeCalibrationEntry(
                    g.Key.Weapon,
                    g.Key.Level,
                    Math.Round(factor, 5),
                    agreement.Intervals,
                    agreement.MovingIntervals,
                    agreement.Correlation,
                    agreement.MedianAbsErrorMovingDeg,
                    agreement.Gain,
                    agreement.Gain is null ? null : Math.Round(agreement.Gain.Value * factor, 5));
            })
            .ToList();

        var passed = yaw0.Correlation >= config.MinCorrelation &&
                     yaw0.MedianAbsErrorMovingDeg <= config.MaxMedianAbsErrorDeg;
        var note = inputs.Cvars is null
            ? "No GameCvars in mouse log metadata: mouse degrees are zero, validation not possible."
            : $"Pass criterion at lag 0 (sync model as fused): r ≥ {config.MinCorrelation}, median |error| on moving intervals " +
              $"(|Δ| ≥ {MovingThresholdDeg}°) ≤ {config.MaxMedianAbsErrorDeg}°. Scoped frames are validated separately (ScopeCalibration).";

        return new ViewAngleValidationReport(
            "demo-frame-delta-vs-mouse-sum-v1",
            inputs.Cvars?.YawDegPerCount,
            inputs.Cvars?.PitchDegPerCount,
            Math.Max(0, frames.Count - 1),
            intervals.Count,
            gap,
            dead,
            scoped,
            noMouse,
            outlier,
            pitchClamp,
            frozen,
            respawn,
            TickTimeSeries.BucketOffsetTicks,
            yaw0,
            pitch0,
            bestLag,
            bestYaw ?? yaw0,
            scan,
            config.MinCorrelation,
            config.MaxMedianAbsErrorDeg,
            inputs.Cvars is not null && passed,
            note,
            calibration);
    }

    internal static AxisAgreement Agreement(IReadOnlyList<double> mouse, IReadOnlyList<double> demo)
    {
        var n = mouse.Count;
        if (n < 3)
        {
            return new AxisAgreement(n, 0, null, null, null, null, null);
        }

        var errors = new List<double>(n);
        var moving = new List<double>();
        double sx = 0, sy = 0, sxx = 0, syy = 0, sxy = 0;
        for (var i = 0; i < n; i++)
        {
            double x = mouse[i], y = demo[i];
            sx += x;
            sy += y;
            sxx += x * x;
            syy += y * y;
            sxy += x * y;
            var e = Math.Abs(x - y);
            errors.Add(e);
            if (Math.Abs(x) >= MovingThresholdDeg || Math.Abs(y) >= MovingThresholdDeg)
            {
                moving.Add(e);
            }
        }

        var cov = sxy - sx * sy / n;
        var vx = sxx - sx * sx / n;
        var vy = syy - sy * sy / n;
        double? r = vx > 0 && vy > 0 ? cov / Math.Sqrt(vx * vy) : null;
        double? gain = sxx > 0 ? sxy / sxx : null;
        return new AxisAgreement(
            n,
            moving.Count,
            r is null ? null : Math.Round(r.Value, 5),
            Round(Percentile(errors, 0.5)),
            Round(Percentile(moving, 0.5)),
            Round(Percentile(moving, 0.95)),
            gain is null ? null : Math.Round(gain.Value, 5));
    }

    /// <summary>Σ mouse degrees of reports whose mapped tick lies in (a − lag, b − lag], in the series' bucket convention.</summary>
    private static double MouseSum(double[] mouseTicks, double[] cum, int a, int b, double lagTicks)
    {
        var lo = Upper(mouseTicks, a - lagTicks + TickTimeSeries.BucketOffsetTicks);
        var hi = Upper(mouseTicks, b - lagTicks + TickTimeSeries.BucketOffsetTicks);
        return cum[hi] - cum[lo];
    }

    private static double? Round(double? v) => v is null ? null : Math.Round(v.Value, 4);

    private static double? Percentile(List<double> values, double p)
    {
        if (values.Count == 0)
        {
            return null;
        }

        var sorted = values.OrderBy(v => v).ToList();
        var pos = p * (sorted.Count - 1);
        var lo = (int)Math.Floor(pos);
        var hi = (int)Math.Ceiling(pos);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (pos - lo);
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

    /// <summary>Number of ticks ≤ x in an ascending array.</summary>
    private static int Upper(double[] ticks, double x)
    {
        int lo = 0, hi = ticks.Length;
        while (lo < hi)
        {
            var mid = (lo + hi) >> 1;
            if (ticks[mid] <= x)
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
}
