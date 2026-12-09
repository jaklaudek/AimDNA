namespace AimDNA.Starter;

/// <summary>
/// Final (2026-12-04) thresholds for demo-only counter-strafe detection (measured on own matches).
/// Units: Source player velocity (horizontal X/Y; Z up is ignored when
/// <see cref="UseHorizontalSpeed"/> is true). Demo velocity = position delta over one 4-tick parser frame (62.5 ms).
/// </summary>
public sealed record CounterStrafeThresholds
{
    /// <summary>
    /// "Full stop" (strict) speed, units/second. 5 u/s ≈ the noise floor of 4-tick position deltas (a standing player reads
    /// 0.0), so the strict metric means "no movement for the whole frame before the shot" — a stand-still, not the
    /// counter-strafe itself. Kept as a diagnostic next to the main (good-shot) metric.
    /// </summary>
    public double MaxSpeedUnitsPerSecond { get; init; } = 5.0;

    /// <summary>
    /// Ticks before <c>weapon_fire</c> to inspect; window = <c>(fireTick - LookbackTicks, fireTick]</c>. 4 = exactly one
    /// parser frame (frames are sampled every 4 ticks @ 64 Hz), so every shot has one velocity sample; shorter windows would
    /// leave ~¾ of shots without a sample, longer ones would read a sample from before the stop.
    /// </summary>
    public int LookbackTicks { get; init; } = 4;

    /// <summary>
    /// When true, speed = sqrt(Vx² + Vy²); when false, full 3D magnitude.
    /// </summary>
    public bool UseHorizontalSpeed { get; init; } = true;

    /// <summary>
    /// A first shot is a counter-strafe candidate when the player ran faster than this fraction of the weapon's maximum speed
    /// during the preceding 500 ms (Leetify-style). On the reference demo the 4-tick rule agreed with the per-tick rule on
    /// 41 / 43 shots.
    /// </summary>
    public double LeetifyMovingSpeedFraction { get; init; } = 0.5d;

    /// <summary>
    /// "Good" shot: 4-tick speed at the shot ≤ this fraction of the weapon's maximum speed. Leetify defines good as per-tick
    /// speed &lt; 34 % of max (where movement inaccuracy starts); 4-tick averaging reads decelerating shots high, and 0.5 gave
    /// the best agreement with the per-tick 34 % rule (39 / 43 shots, de_dust2 reference demo) while staying below the
    /// shift-walk speed (52 % of max), which is not accurate. Was 0.6 (fitted to Leetify's 24 / 39 on one Premier match; it
    /// counted shift-walk shots as good).
    /// </summary>
    public double LeetifyGoodSpeedFraction { get; init; } = 0.5d;

    /// <summary>CS accuracy threshold (movement inaccuracy starts above 34 % of max speed), reported next to the good-shot rate.</summary>
    public double AccurateSpeedFraction { get; init; } = 0.34d;

    /// <summary>Crouched first shots are not counter-strafe candidates (Leetify excludes them; crouch speed is always "slow").</summary>
    public bool LeetifyExcludeDucking { get; init; } = true;

    public static CounterStrafeThresholds Default { get; } = new();
}
