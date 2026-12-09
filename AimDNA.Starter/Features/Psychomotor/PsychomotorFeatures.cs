namespace AimDNA.Starter;

internal sealed record JitterFeatures(
    double WindowMs,
    int CandidateWindows,
    int StillWindows,
    int CalmWindows,
    int StressWindows,
    double? MedianReportsPerStillWindow,
    double? CalmMedianDetrendedRmsDeg,
    double? StressMedianDetrendedRmsDeg,
    double? StressToCalmRmsRatio,
    double? CalmMedianReversalsPerSecond,
    double? StressMedianReversalsPerSecond,
    double? CalmMedianPathSpeedDegPerSecond,
    double? StressMedianPathSpeedDegPerSecond,
    string Note,
    /// <summary>Still windows while scoped (AWP/SSG/auto-sniper), in scoped view degrees; kept out of calm/stress.</summary>
    int ScopedStillWindows = 0,
    double? ScopedMedianDetrendedRmsDeg = null,
    double? ScopedMedianPathSpeedDegPerSecond = null);

internal sealed record FlickEvent(
    int Tick,
    int? RoundIndex,
    double StartTimeMs,
    double DurationMs,
    double PeakSpeedDegPerSecond,
    double AmplitudeDeg,
    bool MicroCorrection,
    double? CorrectionAmplitudeDeg,
    double? CorrectionTimeMs,
    int? TargetUserId,
    /// <summary>Angle from the crosshair to the nearest HasSpotted enemy head in view at flick end (any distance).</summary>
    double? TargetErrorAtEndDeg,
    double? TargetOvershootDeg,
    double? TargetErrorAfterCorrectionDeg,
    bool Scoped = false);

internal sealed record OvershootFeatures(
    double BinMs,
    int FlickCount,
    double? MedianPeakSpeedDegPerSecond,
    double? MedianAmplitudeDeg,
    double? MedianDurationMs,
    int MicroCorrectionCount,
    double? MicroCorrectionRate,
    double? MedianCorrectionAmplitudeDeg,
    double? MedianCorrectionTimeMs,
    int AimedFlickCount,
    int AimedOvershootCount,
    double? AimedOvershootRate,
    double? MedianTargetOvershootDeg,
    double? MedianTargetErrorAtEndDeg,
    int FlicksWithVisibleEnemy,
    double? MedianTargetErrorAfterCorrectionDeg,
    IReadOnlyList<FlickEvent> Flicks,
    string Note,
    /// <summary>Flicks that ran (at least partly) while scoped, in scoped view degrees; every figure above is unscoped-only.</summary>
    int ScopedFlickCount = 0,
    double? ScopedMedianPeakSpeedDegPerSecond = null,
    double? ScopedMedianAmplitudeDeg = null,
    double? ScopedMicroCorrectionRate = null,
    int ScopedAimedFlickCount = 0,
    int ScopedAimedOvershootCount = 0);

/// <summary>
/// B3 features from the raw mouse stream (degrees via cvars). Only time where the local player is alive, unscoped
/// and the view is driven by the mouse (no buy menu / scoreboard) inside the live window is used.
/// </summary>
internal static class PsychomotorFeatures
{
    public const double BinMs = 5d;

    public static JitterFeatures Jitter(MatchInputs inputs, ViewModel view, JitterConfig config)
    {
        var (startTick, endTick) = inputs.LiveWindow;
        var t0 = inputs.Sync.MsAtTick(startTick);
        var t1 = inputs.Sync.MsAtTick(endTick);
        var damageMs = (inputs.Demo.CombatEvents ?? Array.Empty<Cs2CombatEvent>())
            .Where(e => e.EventType == "player_hurt" && e.Tick.HasValue && inputs.Local.Matches(e.VictimUserId, e.VictimSteamId))
            .Select(e => inputs.Sync.MsAtTick(e.Tick!.Value))
            .OrderBy(x => x)
            .ToArray();

        var localTrack = inputs.LocalTrack;
        var mouse = inputs.Mouse;
        var mi = LowerBound(mouse, t0);
        int candidates = 0;
        var calm = new List<(double Rms, double Rev, double Speed, int N)>();
        var stress = new List<(double Rms, double Rev, double Speed, int N)>();
        var scopedStill = new List<(double Rms, double Rev, double Speed, int N)>();
        for (var ws = t0; ws + config.WindowMs <= t1; ws += config.WindowMs)
        {
            var we = ws + config.WindowMs;
            var startIdx = mi;
            while (mi < mouse.Count && mouse[mi].TimeMs < we)
            {
                mi++;
            }

            var tickStart = inputs.Sync.TickAtMs(ws);
            var tickEnd = inputs.Sync.TickAtMs(we);
            if (!Usable(view, tickStart) || !Usable(view, tickEnd))
            {
                continue;
            }

            var scopedWindow = IsScoped(view, tickStart) || IsScoped(view, tickEnd);

            candidates++;
            var n = mi - startIdx;
            if (n < config.MinReportsPerWindow)
            {
                continue;
            }

            var window = new List<MouseAngleSample>(n);
            for (var k = startIdx; k < mi; k++)
            {
                window.Add(mouse[k]);
            }

            var path = window.Sum(m => Math.Sqrt(m.DYawDeg * m.DYawDeg + m.DPitchDeg * m.DPitchDeg));
            var speed = path / (config.WindowMs / 1000d);
            if (speed > config.MaxMeanSpeedDegPerSecond)
            {
                continue;
            }

            var metrics = (DetrendedRms(window, ws), Reversals(window) / (config.WindowMs / 1000d), speed, n);
            if (scopedWindow)
            {
                scopedStill.Add(metrics);
                continue;
            }

            var row = view.RowAtMouseTick(inputs.Sync.TickAtMs(ws));
            var frame = row is null ? null : localTrack.FrameAtOrBefore(row.Tick);
            var blind = frame is not null && (frame.IsBlind == true || frame.FlashDurationRemaining > 0);
            var hurt = RecentDamage(damageMs, ws, we, config.StressAfterDamageMs);
            (blind || hurt ? stress : calm).Add(metrics);
        }

        double? Med(IEnumerable<double> xs) => Median(xs.ToList());
        var calmRms = Med(calm.Select(c => c.Rms));
        var stressRms = Med(stress.Select(c => c.Rms));
        var all = calm.Concat(stress).ToList();
        return new JitterFeatures(
            config.WindowMs,
            candidates,
            all.Count,
            calm.Count,
            stress.Count,
            Med(all.Select(c => (double)c.N)),
            R(calmRms, 4),
            R(stressRms, 4),
            calmRms is > 0 && stressRms.HasValue ? Math.Round(stressRms.Value / calmRms.Value, 3) : null,
            R(Med(calm.Select(c => c.Rev)), 2),
            R(Med(stress.Select(c => c.Rev)), 2),
            R(Med(calm.Select(c => c.Speed)), 3),
            R(Med(stress.Select(c => c.Speed)), 3),
            all.Count == 0
                ? $"No still windows with ≥ {config.MinReportsPerWindow} reports: report rate too low (125 Hz logger) or no still aiming."
                : $"Still window = {config.WindowMs} ms, ≥ {config.MinReportsPerWindow} reports, path speed ≤ {config.MaxMeanSpeedDegPerSecond} °/s; " +
                  $"stress = ≤ {config.StressAfterDamageMs} ms after damage taken or blind. Scoped windows use view degrees " +
                  "(scoped sensitivity applied) and are reported separately.",
            scopedStill.Count,
            R(Med(scopedStill.Select(c => c.Rms)), 4),
            R(Med(scopedStill.Select(c => c.Speed)), 3));
    }

    public static OvershootFeatures Overshoot(MatchInputs inputs, ViewModel view, OvershootConfig config, EyeHeightConfig eye)
    {
        var (startTick, endTick) = inputs.LiveWindow;
        var t0 = inputs.Sync.MsAtTick(startTick);
        var t1 = inputs.Sync.MsAtTick(endTick);
        var nb = (int)Math.Floor((t1 - t0) / BinMs);
        if (nb <= 3)
        {
            return EmptyOvershoot("Live window too short.");
        }

        var vy = new double[nb];
        var vp = new double[nb];
        foreach (var m in inputs.Mouse)
        {
            var b = (int)Math.Floor((m.TimeMs - t0) / BinMs);
            if (b >= 0 && b < nb)
            {
                vy[b] += m.DYawDeg;
                vp[b] += m.DPitchDeg;
            }
        }

        var valid = new bool[nb];
        var scopedBin = new bool[nb];
        for (var b = 0; b < nb; b++)
        {
            var mid = inputs.Sync.TickAtMs(t0 + (b + 0.5) * BinMs);
            valid[b] = Usable(view, mid);
            scopedBin[b] = valid[b] && IsScoped(view, mid);
        }

        var speed = new double[nb];
        var binSec = BinMs / 1000d;
        for (var b = 0; b < nb; b++)
        {
            int lo = Math.Max(0, b - 1), hi = Math.Min(nb - 1, b + 1);
            double sy = 0, sp = 0;
            for (var k = lo; k <= hi; k++)
            {
                sy += vy[k];
                sp += vp[k];
            }

            var w = (hi - lo + 1) * binSec;
            speed[b] = Math.Sqrt(sy * sy + sp * sp) / w;
        }

        var ranges = new List<(int L, int R, double Peak)>();
        for (var b = 0; b < nb;)
        {
            if (speed[b] < config.FlickMinPeakSpeedDegPerSecond)
            {
                b++;
                continue;
            }

            var coreEnd = b;
            while (coreEnd + 1 < nb && speed[coreEnd + 1] >= config.FlickMinPeakSpeedDegPerSecond)
            {
                coreEnd++;
            }

            var peak = 0d;
            for (var k = b; k <= coreEnd; k++)
            {
                peak = Math.Max(peak, speed[k]);
            }

            var floor = config.FlickEndSpeedFraction * peak;
            var l = b;
            while (l > 0 && speed[l - 1] >= floor)
            {
                l--;
            }

            var r = coreEnd;
            while (r + 1 < nb && speed[r + 1] >= floor)
            {
                r++;
            }

            if (ranges.Count > 0 && l <= ranges[^1].R)
            {
                var prev = ranges[^1];
                ranges[^1] = (prev.L, Math.Max(prev.R, r), Math.Max(prev.Peak, peak));
            }
            else
            {
                ranges.Add((l, r, peak));
            }

            b = r + 1;
        }

        var flicks = new List<FlickEvent>();
        for (var i = 0; i < ranges.Count; i++)
        {
            var (l, r, peak) = ranges[i];
            var durationMs = (r - l + 1) * BinMs;
            if (durationMs < config.FlickMinDurationMs)
            {
                continue;
            }

            var ok = true;
            var flickScoped = false;
            double dy = 0, dp = 0;
            for (var k = l; k <= r; k++)
            {
                ok &= valid[k];
                flickScoped |= scopedBin[k];
                dy += vy[k];
                dp += vp[k];
            }

            var amp = Math.Sqrt(dy * dy + dp * dp);
            if (!ok || amp <= 0)
            {
                continue;
            }

            double ux = dy / amp, uy = dp / amp;
            var nextStart = i + 1 < ranges.Count ? ranges[i + 1].L : nb;
            var maxBins = (int)Math.Floor(config.MaxCorrectionDurationMs / BinMs);
            var windowBins = (int)Math.Ceiling(config.CorrectionWindowMs / BinMs);
            // Reversal = largest drop of the along-flick position below its running maximum (the overshoot point).
            double proj = 0, maxProj = 0, reversal = 0;
            int? firstBack = null;
            var minAt = r;
            for (var k = r + 1; k <= Math.Min(r + maxBins, nextStart - 1) && k < nb; k++)
            {
                if (!valid[k])
                {
                    break;
                }

                var step = vy[k] * ux + vp[k] * uy;
                proj += step;
                maxProj = Math.Max(maxProj, proj);
                if (step < 0 && firstBack is null)
                {
                    firstBack = k;
                }

                if (maxProj - proj > reversal)
                {
                    reversal = maxProj - proj;
                    minAt = k;
                }
            }

            var minProj = -reversal;
            var micro = reversal >= config.MinReversalDeg && firstBack is int fb && fb - r <= windowBins;
            var endMs = t0 + (r + 1) * BinMs;
            var startMs = t0 + l * BinMs;
            var endMouseTick = inputs.Sync.TickAtMs(endMs);
            var nearest = AimedTarget(inputs, view, endMouseTick, eye, double.MaxValue);
            var target = nearest is { } nt && nt.ErrorDeg <= config.TargetMatchMaxDeg ? nearest : null;
            double? overshoot = null, afterCorr = null;
            if (target is { } tg)
            {
                overshoot = Math.Round(-(tg.GapYaw * ux + tg.GapPitch * uy), 3);
                if (micro)
                {
                    var corrTarget = AimedTarget(inputs, view, inputs.Sync.TickAtMs(t0 + (minAt + 1) * BinMs), eye, double.MaxValue, tg.UserId);
                    afterCorr = corrTarget is { } c ? Math.Round(c.ErrorDeg, 3) : null;
                }
            }

            var demoTick = ViewModel.DemoTickOf(inputs.Sync.TickAtMs(startMs));
            flicks.Add(new FlickEvent(
                (int)Math.Floor(demoTick),
                inputs.RoundIndexAt(demoTick),
                Math.Round(startMs, 3),
                durationMs,
                Math.Round(peak, 1),
                Math.Round(amp, 3),
                micro,
                micro ? Math.Round(-minProj, 3) : null,
                micro ? (minAt - r) * BinMs : null,
                target?.UserId,
                nearest is { } t ? Math.Round(t.ErrorDeg, 3) : null,
                overshoot,
                afterCorr,
                flickScoped));
        }

        var scopedFlicks = flicks.Where(f => f.Scoped).ToList();
        var scopedAimed = scopedFlicks.Where(f => f.TargetUserId.HasValue).ToList();
        var allFlicks = flicks;
        flicks = flicks.Where(f => !f.Scoped).ToList();
        var micros = flicks.Where(f => f.MicroCorrection).ToList();
        var aimed = flicks.Where(f => f.TargetUserId.HasValue).ToList();
        var over = aimed.Where(f => f.TargetOvershootDeg > 0).ToList();
        return new OvershootFeatures(
            BinMs,
            flicks.Count,
            R(Median(flicks.Select(f => f.PeakSpeedDegPerSecond).ToList()), 1),
            R(Median(flicks.Select(f => f.AmplitudeDeg).ToList()), 3),
            R(Median(flicks.Select(f => f.DurationMs).ToList()), 1),
            micros.Count,
            flicks.Count == 0 ? null : Math.Round(micros.Count / (double)flicks.Count, 4),
            R(Median(micros.Select(f => f.CorrectionAmplitudeDeg!.Value).ToList()), 3),
            R(Median(micros.Select(f => f.CorrectionTimeMs!.Value).ToList()), 1),
            aimed.Count,
            over.Count,
            aimed.Count == 0 ? null : Math.Round(over.Count / (double)aimed.Count, 4),
            R(Median(over.Select(f => f.TargetOvershootDeg!.Value).ToList()), 3),
            R(Median(aimed.Select(f => f.TargetErrorAtEndDeg!.Value).ToList()), 3),
            flicks.Count(f => f.TargetErrorAtEndDeg.HasValue),
            R(Median(aimed.Where(f => f.TargetErrorAfterCorrectionDeg.HasValue).Select(f => f.TargetErrorAfterCorrectionDeg!.Value).ToList()), 3),
            allFlicks,
            $"Speed from {BinMs} ms bins, 3-bin moving average. Flick = peak ≥ {config.FlickMinPeakSpeedDegPerSecond} °/s, " +
            $"bounds at {config.FlickEndSpeedFraction:P0} of peak, ≥ {config.FlickMinDurationMs} ms. Micro-correction = movement against the flick " +
            $"starting ≤ {config.CorrectionWindowMs} ms after its end, net ≥ {config.MinReversalDeg}° within {config.MaxCorrectionDurationMs} ms " +
            $"(before the next flick). Aimed = a HasSpotted enemy head in view ≤ {config.TargetMatchMaxDeg}° from the crosshair at flick end; " +
            "overshoot > 0 = crosshair passed the head along the flick direction. Headline figures are unscoped flicks; flicks that ran " +
            "while scoped are flagged (Scoped), measured in scoped view degrees (zoom sensitivity applied) and summarised in Scoped* fields.",
            scopedFlicks.Count,
            R(Median(scopedFlicks.Select(f => f.PeakSpeedDegPerSecond).ToList()), 1),
            R(Median(scopedFlicks.Select(f => f.AmplitudeDeg).ToList()), 3),
            scopedFlicks.Count == 0 ? null : Math.Round(scopedFlicks.Count(f => f.MicroCorrection) / (double)scopedFlicks.Count, 4),
            scopedAimed.Count,
            scopedAimed.Count(f => f.TargetOvershootDeg > 0));
    }

    private sealed record TargetHit(int UserId, double ErrorDeg, double GapYaw, double GapPitch);

    /// <summary>Nearest HasSpotted, alive enemy head in view at a mouse-mapped tick; gap = view change needed to reach it.</summary>
    private static TargetHit? AimedTarget(
        MatchInputs inputs,
        ViewModel view,
        double mouseTick,
        EyeHeightConfig eye,
        double maxErrorDeg,
        int? onlyUserId = null)
    {
        var v = view.ViewAtMouseTick(mouseTick);
        if (v is not { } vv || vv.Row.X is null)
        {
            return null;
        }

        var demoTick = ViewModel.DemoTickOf(mouseTick);
        var spotted = inputs.LocalTrack.FrameAtOrBefore(demoTick)?.SpottedEnemyUserIds ?? Array.Empty<int>();
        var eyePos = new Vec3(vv.Row.X.Value, vv.Row.Y!.Value, vv.Row.Z!.Value + FovGeometry.EyeHeight(vv.Row.IsDucking, eye));
        TargetHit? best = null;
        foreach (var uid in spotted)
        {
            if (onlyUserId.HasValue && uid != onlyUserId.Value)
            {
                continue;
            }

            var pose = inputs.TrackOf(uid)?.At(demoTick);
            if (pose is null || pose.IsAlive != true)
            {
                continue;
            }

            var p = FovGeometry.Project(eyePos, vv.Pitch, vv.Yaw, pose.Eye(eye), inputs.DisplayAt(vv.Row));
            if (!p.InFov || p.AngleOffAxisDeg > maxErrorDeg || (best is not null && p.AngleOffAxisDeg >= best.ErrorDeg))
            {
                continue;
            }

            best = new TargetHit(uid, p.AngleOffAxisDeg, -p.YawOffsetDeg, -p.PitchOffsetDeg);
        }

        return best;
    }

    private static bool Usable(ViewModel view, double mouseTick)
    {
        var row = view.RowAtMouseTick(mouseTick);
        return row is not null && row.IsAlive == true && !row.ViewFrozen && row.Yaw.HasValue;
    }

    private static bool IsScoped(ViewModel view, double mouseTick) => view.RowAtMouseTick(mouseTick)?.IsScoped == true;

    /// <summary>Any damage taken in [start − span, end).</summary>
    private static bool RecentDamage(double[] damageMs, double windowStartMs, double windowEndMs, double spanMs)
    {
        var i = Array.BinarySearch(damageMs, windowStartMs - spanMs);
        if (i < 0)
        {
            i = ~i;
        }

        return i < damageMs.Length && damageMs[i] < windowEndMs;
    }

    /// <summary>RMS distance of the cumulative angle path from its least-squares line (per axis), degrees.</summary>
    internal static double DetrendedRms(IReadOnlyList<MouseAngleSample> window, double windowStartMs)
    {
        var n = window.Count;
        if (n < 3)
        {
            return 0;
        }

        var ts = new double[n];
        var ys = new double[n];
        var ps = new double[n];
        double cy = 0, cp = 0;
        for (var i = 0; i < n; i++)
        {
            cy += window[i].DYawDeg;
            cp += window[i].DPitchDeg;
            ts[i] = window[i].TimeMs - windowStartMs;
            ys[i] = cy;
            ps[i] = cp;
        }

        return Math.Sqrt((ResidualSq(ts, ys) + ResidualSq(ts, ps)) / n);
    }

    /// <summary>Sign changes of consecutive non-zero dx plus those of dy.</summary>
    internal static int Reversals(IReadOnlyList<MouseAngleSample> window)
    {
        int Count(Func<MouseAngleSample, int> d)
        {
            var last = 0;
            var c = 0;
            foreach (var m in window)
            {
                var s = Math.Sign(d(m));
                if (s == 0)
                {
                    continue;
                }

                if (last != 0 && s != last)
                {
                    c++;
                }

                last = s;
            }

            return c;
        }

        return Count(m => m.Dx) + Count(m => m.Dy);
    }

    private static double ResidualSq(double[] x, double[] y)
    {
        var n = x.Length;
        double mx = x.Average(), my = y.Average(), sxx = 0, sxy = 0;
        for (var i = 0; i < n; i++)
        {
            sxx += (x[i] - mx) * (x[i] - mx);
            sxy += (x[i] - mx) * (y[i] - my);
        }

        var slope = sxx > 0 ? sxy / sxx : 0;
        var acc = 0d;
        for (var i = 0; i < n; i++)
        {
            var e = y[i] - (my + slope * (x[i] - mx));
            acc += e * e;
        }

        return acc;
    }

    private static int LowerBound(IReadOnlyList<MouseAngleSample> mouse, double timeMs)
    {
        int lo = 0, hi = mouse.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) >> 1;
            if (mouse[mid].TimeMs < timeMs)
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

    internal static double? Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0)
        {
            return null;
        }

        var s = values.OrderBy(v => v).ToList();
        var mid = s.Count / 2;
        return s.Count % 2 == 1 ? s[mid] : (s[mid - 1] + s[mid]) / 2d;
    }

    private static double? R(double? v, int digits) => v is null ? null : Math.Round(v.Value, digits);

    private static OvershootFeatures EmptyOvershoot(string note) =>
        new(BinMs, 0, null, null, null, 0, null, null, null, 0, 0, null, null, null, 0, null, Array.Empty<FlickEvent>(), note);
}
