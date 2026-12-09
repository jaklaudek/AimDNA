namespace AimDNA.Starter;

internal sealed record AccuracyStats(
    string Key,
    int Shots,
    int Hits,
    int HeadshotHits,
    int Kills,
    int HeadshotKills,
    int Damage,
    double? Accuracy,
    double? HeadshotHitShare);

internal sealed record CounterStrafeFeatures(
    double MaxSpeedUnitsPerSecond,
    int LookbackTicks,
    double MovingSpeedUnitsPerSecond,
    double MovingLookbackMs,
    int GunShots,
    int GunShotsStill,
    double? StillShotRate,
    int FirstShots,
    int FirstShotsStill,
    double? FirstShotStillRate,
    int FirstShotsAfterMoving,
    int CounterStrafes,
    double? CounterStrafeRate,
    int ShotsWithoutVelocity,
    double? MedianSpeedAtFirstShot,
    CounterStrafeLeetifyStyle? LeetifyStyle = null);

/// <summary>
/// Counter-strafe as Leetify reports it: among first shots that follow running (peak speed &gt; <see cref="MovingSpeedFraction"/> ×
/// the weapon's max speed within the last 500 ms), the share fired at ≤ <see cref="GoodSpeedFraction"/> × max speed.
/// The strict fields of <see cref="CounterStrafeFeatures"/> (first shot after &gt; 100 u/s, ≤ 5 u/s) stay the stricter definition.
/// </summary>
internal sealed record CounterStrafeLeetifyStyle(
    double MovingSpeedFraction,
    double GoodSpeedFraction,
    double AccurateSpeedFraction,
    int EligibleShots,
    int GoodShots,
    double? GoodRatio,
    int AccurateShots,
    double? AccurateRatio,
    int StrictShots,
    double? StrictRatio,
    string Note,
    /// <summary>First shots fired crouched; excluded from eligibility when LeetifyExcludeDucking (as Leetify does).</summary>
    int CrouchedShots = 0);

/// <summary>One gun shot as classified for counter-strafe (see <see cref="CombatFeatures.ClassifyCounterStrafeShots"/>).</summary>
internal sealed record CounterStrafeShot(
    int Tick,
    string? Weapon,
    bool HasSample,
    double? Speed,
    bool Still,
    bool IsFirst,
    bool AfterMoving,
    bool Ducking,
    bool LeetifyEligible,
    bool LeetifyGood,
    bool LeetifyAccurate);

internal sealed record KillRecord(
    int KillTick,
    int? RoundIndex,
    int? VictimUserId,
    string? VictimName,
    string? Weapon,
    bool Headshot,
    int? OnsetTick,
    double? TtkMs,
    double? CrosshairErrorAtOnsetDeg,
    double? SpeedAtLastShot);

internal sealed record TtkFeatures(
    int Kills,
    int KillsWithOnset,
    double? MedianTtkMs,
    double? MeanTtkMs,
    double MaxOnsetToKillMs,
    IReadOnlyList<KillRecord> KillList);

internal sealed record CrosshairPlacementFeatures(
    int Engagements,
    double? MedianAngleDeg,
    double? MeanAngleDeg,
    double? MedianAbsYawDeg,
    double? MedianAbsPitchDeg,
    double? MedianOffsetPx,
    double? ShareWithin5Deg,
    string Note);

internal sealed record CombatFeatureSet(
    AccuracyStats Overall,
    IReadOnlyList<AccuracyStats> ByWeapon,
    IReadOnlyList<AccuracyStats> ByRound,
    CounterStrafeFeatures CounterStrafe,
    TtkFeatures? Ttk,
    CrosshairPlacementFeatures? CrosshairPlacement);

/// <summary>
/// B4. Demo-only parts (accuracy, counter-strafe) need no sync; TTK and crosshair placement use FOV onsets.
/// Shots = local gun <c>weapon_fire</c> in the live window; hits = <c>player_hurt</c> events by the local player on
/// another player with a gun (shotguns can produce several events per shot, so their accuracy can exceed 1).
/// </summary>
internal static class CombatFeatures
{
    /// <summary>"Moving" before a first shot: horizontal speed above this in the preceding window.</summary>
    public const double MovingSpeedUnitsPerSecond = 100d;
    public const double MovingLookbackMs = 500d;
    public const double FirstShotGapMs = 250d;
    public const int HeadHitGroup = 1;

    public static CombatFeatureSet Compute(MatchInputs inputs, FeatureConfig config, FovOnsetResult? fov)
    {
        var (start, end) = inputs.LiveWindow;
        bool Live(int? tick) => tick is int t && t >= start && t <= end;
        var shots = LocalGunShots(inputs);
        var combat = (inputs.Demo.CombatEvents ?? Array.Empty<Cs2CombatEvent>())
            .Where(e => Live(e.Tick) && inputs.Local.Matches(e.AttackerUserId, e.AttackerSteamId) &&
                        !inputs.Local.Matches(e.VictimUserId, e.VictimSteamId))
            .ToList();
        var hurts = combat.Where(e => e.EventType == "player_hurt" && WeaponClassifier.IsClickFiredGun(Weapon(e.Weapon))).ToList();
        var kills = combat.Where(e => e.EventType == "player_death").OrderBy(e => e.Tick).ToList();

        AccuracyStats Stats(string key, Func<int, string?, bool> include)
        {
            var s = shots.Count(e => include(e.Tick!.Value, Weapon(e.Weapon)));
            var h = hurts.Where(e => include(e.Tick!.Value, Weapon(e.Weapon))).ToList();
            var k = kills.Where(e => include(e.Tick!.Value, Weapon(e.Weapon))).ToList();
            return new AccuracyStats(
                key,
                s,
                h.Count,
                h.Count(e => e.HitGroup == HeadHitGroup),
                k.Count,
                k.Count(e => e.HitGroup == HeadHitGroup),
                h.Sum(e => e.Damage ?? 0),
                s == 0 ? null : Math.Round(h.Count / (double)s, 4),
                h.Count == 0 ? null : Math.Round(h.Count(e => e.HitGroup == HeadHitGroup) / (double)h.Count, 4));
        }

        var weapons = shots.Select(e => Weapon(e.Weapon)).Concat(kills.Select(e => Weapon(e.Weapon)))
            .Where(w => w is not null).Distinct().OrderBy(w => w, StringComparer.Ordinal).ToList();
        var byWeapon = weapons.Select(w => Stats(w!, (_, wp) => wp == w)).ToList();
        var byRound = Enumerable.Range(1, inputs.LiveRoundStarts.Count)
            .Select(r => Stats($"round_{r}", (t, _) => inputs.RoundIndexAt(t) == r))
            .ToList();

        var counter = CounterStrafe(inputs, shots, config.CounterStrafe);
        TtkFeatures? ttk = null;
        CrosshairPlacementFeatures? placement = null;
        if (fov is not null)
        {
            ttk = Ttk(inputs, kills, fov, config.Ttk);
            placement = CrosshairPlacement(EngagementOpenings(fov.Onsets, inputs, config.Rt));
        }

        return new CombatFeatureSet(Stats("all", (_, _) => true), byWeapon, byRound, counter, ttk, placement);
    }

    /// <summary>Local click-fired gun shots (<c>weapon_fire</c>) inside the live window, in tick order.</summary>
    internal static List<Cs2WeaponFireEvent> LocalGunShots(MatchInputs inputs)
    {
        var (start, end) = inputs.LiveWindow;
        return (inputs.Demo.WeaponFireEvents ?? Array.Empty<Cs2WeaponFireEvent>())
            .Where(e => e.Tick is int t && t >= start && t <= end && inputs.Local.Matches(e.UserId, e.SteamId) &&
                        WeaponClassifier.IsClickFiredGun(e.Weapon))
            .OrderBy(e => e.Tick)
            .ToList();
    }

    /// <summary>
    /// Per-shot counter-strafe classification shared by <see cref="CounterStrafe"/> and the fatigue analysis.
    /// Every gun shot gets a record; <see cref="CounterStrafeShot.HasSample"/> = false when no velocity frame fell in the window.
    /// </summary>
    internal static IReadOnlyList<CounterStrafeShot> ClassifyCounterStrafeShots(
        MatchInputs inputs,
        IReadOnlyList<Cs2WeaponFireEvent> gunShots,
        CounterStrafeThresholds thresholds)
    {
        var frames = inputs.LocalFrames.Where(f => f.VelocityX.HasValue && f.VelocityY.HasValue).ToList();
        var velocity = frames
            .Select(f => new VelocitySample(f.Tick!.Value, f.VelocityX!.Value, f.VelocityY!.Value, f.VelocityZ ?? 0))
            .ToList();
        var ticks = velocity.Select(v => v.Tick).ToArray();
        var movingTicks = (int)Math.Round(MovingLookbackMs / inputs.Sync.MsPerTick);
        var result = new List<CounterStrafeShot>(gunShots.Count);
        double? lastShotMs = null;
        foreach (var shot in gunShots)
        {
            var tick = shot.Tick!.Value;
            var window = Window(velocity, ticks, tick - thresholds.LookbackTicks, tick);
            var r = CounterStrafeCalculator.Evaluate(window, tick, thresholds);
            var shotMs = inputs.Sync.MsAtTick(tick);
            var isFirst = lastShotMs is null || shotMs - lastShotMs.Value >= FirstShotGapMs;
            lastShotMs = shotMs;
            if (r.SampleCountInWindow == 0)
            {
                result.Add(new CounterStrafeShot(tick, shot.Weapon, false, null, false, isFirst, false, false, false, false, false));
                continue;
            }

            var speed = r.MinSpeedInWindow!.Value;
            if (!isFirst)
            {
                result.Add(new CounterStrafeShot(tick, shot.Weapon, true, speed, r.Succeeded, false, false, false, false, false, false));
                continue;
            }

            var before = Window(velocity, ticks, tick - thresholds.LookbackTicks - movingTicks, tick - thresholds.LookbackTicks);
            var afterMoving = before.Any(v => Math.Sqrt(v.Vx * v.Vx + v.Vy * v.Vy) > MovingSpeedUnitsPerSecond);
            var maxSpeed = WeaponClassifier.GetMaxSpeedUnitsPerSecond(shot.Weapon);
            var ducking = thresholds.LeetifyExcludeDucking && DuckingAt(frames, r.MinSpeedTick ?? tick);
            var eligible = !ducking &&
                           before.Any(v => Math.Sqrt(v.Vx * v.Vx + v.Vy * v.Vy) > thresholds.LeetifyMovingSpeedFraction * maxSpeed);
            result.Add(new CounterStrafeShot(
                tick,
                shot.Weapon,
                true,
                speed,
                r.Succeeded,
                true,
                afterMoving,
                ducking,
                eligible,
                eligible && speed <= thresholds.LeetifyGoodSpeedFraction * maxSpeed,
                eligible && speed <= thresholds.AccurateSpeedFraction * maxSpeed));
        }

        return result;
    }

    private static bool DuckingAt(List<Cs2PlayerStateSample> frames, int tick)
    {
        Cs2PlayerStateSample? last = null;
        foreach (var f in frames)
        {
            if (f.Tick > tick)
            {
                break;
            }

            last = f;
        }

        return last?.IsDucking == true;
    }

    internal static CounterStrafeFeatures CounterStrafe(
        MatchInputs inputs,
        IReadOnlyList<Cs2WeaponFireEvent> gunShots,
        CounterStrafeThresholds thresholds)
    {
        var shots = ClassifyCounterStrafeShots(inputs, gunShots, thresholds);
        var sampled = shots.Where(s => s.HasSample).ToList();
        var first = sampled.Where(s => s.IsFirst).ToList();
        var afterMoving = first.Where(s => s.AfterMoving).ToList();
        var eligible = first.Where(s => s.LeetifyEligible).ToList();
        var still = sampled.Count(s => s.Still);
        var noSample = shots.Count - sampled.Count;
        var evaluated = gunShots.Count - noSample;
        int lsGood = eligible.Count(s => s.LeetifyGood), lsAccurate = eligible.Count(s => s.LeetifyAccurate), lsStrict = eligible.Count(s => s.Still);
        return new CounterStrafeFeatures(
            thresholds.MaxSpeedUnitsPerSecond,
            thresholds.LookbackTicks,
            MovingSpeedUnitsPerSecond,
            MovingLookbackMs,
            gunShots.Count,
            still,
            evaluated == 0 ? null : Math.Round(still / (double)evaluated, 4),
            first.Count,
            first.Count(s => s.Still),
            first.Count == 0 ? null : Math.Round(first.Count(s => s.Still) / (double)first.Count, 4),
            afterMoving.Count,
            afterMoving.Count(s => s.Still),
            afterMoving.Count == 0 ? null : Math.Round(afterMoving.Count(s => s.Still) / (double)afterMoving.Count, 4),
            noSample,
            Round(PsychomotorFeatures.Median(first.Select(s => s.Speed!.Value).ToList()), 2),
            new CounterStrafeLeetifyStyle(
                thresholds.LeetifyMovingSpeedFraction,
                thresholds.LeetifyGoodSpeedFraction,
                thresholds.AccurateSpeedFraction,
                eligible.Count,
                lsGood,
                eligible.Count == 0 ? null : Math.Round(lsGood / (double)eligible.Count, 4),
                lsAccurate,
                eligible.Count == 0 ? null : Math.Round(lsAccurate / (double)eligible.Count, 4),
                lsStrict,
                eligible.Count == 0 ? null : Math.Round(lsStrict / (double)eligible.Count, 4),
                "First shots (≥ 250 ms after the previous, not crouched) preceded by running > MovingSpeedFraction × weapon max speed " +
                "in 500 ms; good = speed at the shot ≤ GoodSpeedFraction × max speed (0.5 on 4-tick demo velocity ≈ Leetify's 34 % on " +
                "per-tick velocity, below the 52 % shift-walk speed; see DECISIONS 2026-12-04), accurate = ≤ AccurateSpeedFraction × max " +
                "(CS accuracy limit, under-counts on 4-tick velocity), strict = ≤ MaxSpeedUnitsPerSecond (full stop for ≥ 62.5 ms). " +
                "Speed = position delta over the last 4-tick demo frame.",
                CrouchedShots: first.Count(s => s.Ducking)));
    }

    internal static TtkFeatures Ttk(MatchInputs inputs, IReadOnlyList<Cs2CombatEvent> kills, FovOnsetResult fov, TtkConfig config)
    {
        var list = new List<KillRecord>();
        foreach (var k in kills)
        {
            var tick = k.Tick!.Value;
            var killMs = inputs.Sync.MsAtTick(tick);
            var onset = fov.Onsets
                .Where(o => o.EnemyUserId == k.VictimUserId && o.OnsetTick <= tick && killMs - o.OnsetTimeMs <= config.MaxOnsetToKillMs)
                .OrderBy(o => o.OnsetTick)
                .LastOrDefault();
            var speed = inputs.LocalTrack.FrameAtOrBefore(tick) is { VelocityX: { } vx, VelocityY: { } vy } f
                ? Math.Round(Math.Sqrt(vx * vx + vy * vy), 2)
                : (double?)null;
            list.Add(new KillRecord(
                tick,
                inputs.RoundIndexAt(tick),
                k.VictimUserId,
                k.VictimName,
                Weapon(k.Weapon),
                k.HitGroup == HeadHitGroup,
                onset?.Tick,
                onset is null ? null : Math.Round(killMs - onset.OnsetTimeMs, 2),
                onset?.AngleOffAxisDeg,
                speed));
        }

        var ttks = list.Where(x => x.TtkMs.HasValue).Select(x => x.TtkMs!.Value).ToList();
        return new TtkFeatures(
            list.Count,
            ttks.Count,
            Round(PsychomotorFeatures.Median(ttks), 2),
            ttks.Count == 0 ? null : Math.Round(ttks.Average(), 2),
            config.MaxOnsetToKillMs,
            list);
    }

    /// <summary>Same grouping as RT v2 (respot ≤ RespotMergeMs, follow-up ≤ EngagementWindowMs), without clicks.</summary>
    internal static IReadOnlyList<FovOnset> EngagementOpenings(IReadOnlyList<FovOnset> onsets, MatchInputs inputs, RtConfig rt)
    {
        var result = new List<FovOnset>();
        double? openMs = null;
        foreach (var o in onsets.OrderBy(o => o.OnsetTimeMs))
        {
            var respot = o.LastVisibleTick is int seen && o.OnsetTimeMs - inputs.Sync.MsAtTick(seen) <= rt.RespotMergeMs;
            if (respot)
            {
                continue;
            }

            if (openMs is double om && o.OnsetTimeMs - om <= rt.EngagementWindowMs)
            {
                continue;
            }

            openMs = o.OnsetTimeMs;
            result.Add(o);
        }

        return result;
    }

    internal static CrosshairPlacementFeatures CrosshairPlacement(IReadOnlyList<FovOnset> openings)
    {
        var angles = openings.Select(o => o.AngleOffAxisDeg).ToList();
        return new CrosshairPlacementFeatures(
            openings.Count,
            Round(PsychomotorFeatures.Median(angles), 3),
            angles.Count == 0 ? null : Math.Round(angles.Average(), 3),
            Round(PsychomotorFeatures.Median(openings.Select(o => Math.Abs(o.YawOffsetDeg)).ToList()), 3),
            Round(PsychomotorFeatures.Median(openings.Select(o => Math.Abs(o.PitchOffsetDeg)).ToList()), 3),
            Round(PsychomotorFeatures.Median(openings.Select(o => Math.Sqrt(o.OffsetXPx * o.OffsetXPx + o.OffsetYPx * o.OffsetYPx)).ToList()), 1),
            angles.Count == 0 ? null : Math.Round(angles.Count(a => a <= 5d) / (double)angles.Count, 4),
            "Angle from the crosshair to the enemy head (origin + eye height) at the FOV onset that opens each engagement; " +
            "px on the monitor of the session display profile.");
    }

    private static List<VelocitySample> Window(List<VelocitySample> velocity, int[] ticks, int fromExclusive, int toInclusive)
    {
        var i = Array.BinarySearch(ticks, fromExclusive + 1);
        if (i < 0)
        {
            i = ~i;
        }

        var result = new List<VelocitySample>();
        for (; i < velocity.Count && velocity[i].Tick <= toInclusive; i++)
        {
            result.Add(velocity[i]);
        }

        return result;
    }

    private static string? Weapon(string? w) =>
        string.IsNullOrWhiteSpace(w) ? null : w.StartsWith("weapon_", StringComparison.Ordinal) ? w : "weapon_" + w;

    private static double? Round(double? v, int digits) => v is null ? null : Math.Round(v.Value, digits);
}
