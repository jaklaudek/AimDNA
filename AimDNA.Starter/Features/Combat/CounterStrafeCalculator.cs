namespace AimDNA.Starter;

/// <summary>
/// One velocity sample at a demo tick (demo-only; no mouse log required).
/// </summary>
/// <param name="Tick">Demo tick index.</param>
/// <param name="Vx">Velocity X (horizontal).</param>
/// <param name="Vy">Velocity Y (horizontal in Source Z-up).</param>
/// <param name="Vz">Velocity Z (vertical; ignored when using horizontal speed).</param>
public readonly record struct VelocitySample(int Tick, double Vx, double Vy, double Vz);

/// <summary>
/// Result of evaluating whether velocity was near zero in the lookback window before fire.
/// </summary>
/// <param name="Succeeded">True if min speed in window ≤ threshold.</param>
/// <param name="FireTick">The weapon_fire tick that was evaluated.</param>
/// <param name="MinSpeedInWindow">Minimum speed found in the window; null if no samples.</param>
/// <param name="MinSpeedTick">Tick of the minimum-speed sample; null if no samples.</param>
/// <param name="SampleCountInWindow">How many samples fell inside the lookback window.</param>
/// <param name="Reason">Short English reason when not succeeded or when edge-cased.</param>
public sealed record CounterStrafeResult(
    bool Succeeded,
    int FireTick,
    double? MinSpeedInWindow,
    int? MinSpeedTick,
    int SampleCountInWindow,
    string? Reason);

/// <summary>
/// Pure demo-only counter-strafe check: velocity magnitude ≈ 0 within a configurable window before weapon_fire.
/// Not wired into fusion yet — callable API for later Milestone B.
/// </summary>
public static class CounterStrafeCalculator
{
    /// <summary>
    /// Decide whether a counter-strafe succeeded around <paramref name="weaponFireTick"/>.
    /// </summary>
    /// <param name="samples">Velocity samples (any order); only those in the lookback window are used.</param>
    /// <param name="weaponFireTick">Tick of the weapon_fire event.</param>
    /// <param name="thresholds">Optional thresholds; defaults to <see cref="CounterStrafeThresholds.Default"/>.</param>
    public static CounterStrafeResult Evaluate(
        IReadOnlyList<VelocitySample> samples,
        int weaponFireTick,
        CounterStrafeThresholds? thresholds = null)
    {
        ArgumentNullException.ThrowIfNull(samples);
        var t = thresholds ?? CounterStrafeThresholds.Default;

        if (t.LookbackTicks < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(thresholds),
                t.LookbackTicks,
                "LookbackTicks must be ≥ 1.");
        }

        if (t.MaxSpeedUnitsPerSecond < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(thresholds),
                t.MaxSpeedUnitsPerSecond,
                "MaxSpeedUnitsPerSecond must be ≥ 0.");
        }

        var windowStartExclusive = weaponFireTick - t.LookbackTicks;
        double? minSpeed = null;
        int? minTick = null;
        var count = 0;

        for (var i = 0; i < samples.Count; i++)
        {
            var s = samples[i];
            if (s.Tick <= windowStartExclusive || s.Tick > weaponFireTick)
            {
                continue;
            }

            count++;
            var speed = Speed(s, t.UseHorizontalSpeed);
            if (minSpeed is null || speed < minSpeed.Value)
            {
                minSpeed = speed;
                minTick = s.Tick;
            }
        }

        if (count == 0)
        {
            return new CounterStrafeResult(
                Succeeded: false,
                FireTick: weaponFireTick,
                MinSpeedInWindow: null,
                MinSpeedTick: null,
                SampleCountInWindow: 0,
                Reason: "No velocity samples in lookback window before weapon_fire.");
        }

        var succeeded = minSpeed!.Value <= t.MaxSpeedUnitsPerSecond;
        return new CounterStrafeResult(
            Succeeded: succeeded,
            FireTick: weaponFireTick,
            MinSpeedInWindow: minSpeed,
            MinSpeedTick: minTick,
            SampleCountInWindow: count,
            Reason: succeeded
                ? null
                : $"Min speed {minSpeed.Value:F3} > threshold {t.MaxSpeedUnitsPerSecond:F3}.");
    }

    private static double Speed(VelocitySample s, bool horizontalOnly)
    {
        if (horizontalOnly)
        {
            return Math.Sqrt(s.Vx * s.Vx + s.Vy * s.Vy);
        }

        return Math.Sqrt(s.Vx * s.Vx + s.Vy * s.Vy + s.Vz * s.Vz);
    }
}
