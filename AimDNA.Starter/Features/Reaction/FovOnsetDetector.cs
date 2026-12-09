namespace AimDNA.Starter;

/// <summary>
/// First moment an enemy is both HasSpotted and on screen: enemy head (origin + eye height) inside the game image
/// of the local view. Trigger "spotted" = the HasSpotted mask rose while the head was already in view
/// (frame-quantised, 62.5 ms); "fov_entry" = the head crossed the image edge while spotted (sub-tick, interpolated
/// on the normalised edge margin of the mouse-refined view).
/// </summary>
internal sealed record FovOnset(
    int Tick,
    double OnsetTick,
    double OnsetTimeMs,
    int EnemyUserId,
    ulong? EnemySteamId,
    string? EnemyName,
    int? RoundIndex,
    string Trigger,
    int SpottedSinceTick,
    double ShiftFromSpottedMs,
    int? LastVisibleTick,
    bool LocalScoped,
    string? LocalWeapon,
    double DistanceUnits,
    double AngleOffAxisDeg,
    double YawOffsetDeg,
    double PitchOffsetDeg,
    double OffsetXPx,
    double OffsetYPx,
    int? ZoomLevel = null,
    /// <summary>Zoom FOV (4:3 base degrees) the onset was evaluated with while scoped; null = unscoped FOV.</summary>
    double? ZoomFovDeg = null);

internal sealed record FovOnsetComparison(
    string Method,
    double HorizontalFovDeg,
    double VerticalFovDeg,
    string ViewSource,
    int HasSpottedOnsets,
    int FovOnsets,
    int SpottedIntervalsNeverInFov,
    int OnsetsTriggeredBySpotted,
    int OnsetsTriggeredByFovEntry,
    int OnsetsWhileScoped,
    double? MedianShiftFromSpottedMs,
    double? P90ShiftFromSpottedMs,
    double? MeanAngleOffAxisDeg);

internal sealed record FovOnsetResult(IReadOnlyList<FovOnset> Onsets, FovOnsetComparison Comparison)
{
    public IReadOnlyList<SpottedOnsetTimed> ForReactionTime(SyncTimeModel sync) =>
        Onsets
            .Select(o => new SpottedOnsetTimed(
                o.Tick,
                o.EnemySteamId,
                o.OnsetTimeMs,
                o.EnemyUserId,
                o.LastVisibleTick is int seen ? sync.MsAtTick(seen) : null,
                o.LocalScoped,
                o.ZoomLevel))
            .ToList();
}

internal static class FovOnsetDetector
{
    public const string MethodName = "hasspotted-and-head-in-fov-v1";

    public static FovOnsetResult Detect(MatchInputs inputs, EyeHeightConfig eye)
    {
        var frames = inputs.LocalFrames;
        if (frames.Count == 0)
        {
            return Empty(inputs);
        }

        var start = frames[0].Tick!.Value;
        var end = inputs.DemoEndTick ?? frames[^1].Tick!.Value;
        var series = TickTimeSeries.Build(inputs, start, end);
        var localTrack = new PlayerTrack(frames);
        var localUser = inputs.Local.UserId;
        var tracks = inputs.FramesByUserId
            .Where(kv => kv.Key != localUser)
            .OrderBy(kv => kv.Key)
            .Select(kv => (UserId: kv.Key, Track: new PlayerTrack(kv.Value), Name: kv.Value.FirstOrDefault()?.PlayerName))
            .ToList();
        var display = inputs.Display;

        var visible = new HashSet<int>();
        var spottedSince = new Dictionary<int, int>();
        var spottedHadFov = new Dictionary<int, bool>();
        var lastVisible = new Dictionary<int, int>();
        var prevMargin = new Dictionary<int, double>();
        double? prevZoomFov = null;
        var onsets = new List<FovOnset>();
        int spottedOnsets = 0, neverInFov = 0;

        void CloseSpotted(int uid)
        {
            if (spottedSince.Remove(uid) && spottedHadFov.Remove(uid, out var had) && !had)
            {
                neverInFov++;
            }
        }

        foreach (var row in series.Rows)
        {
            var t = row.Tick;
            var viewDisplay = inputs.DisplayAt(row);
            var zoomFov = row.IsScoped == true ? ScopeModel.ZoomFovDeg(inputs.Scope, row.ActiveWeapon, row.ZoomLevel) : null;
            if (zoomFov != prevZoomFov)
            {
                // The normalised edge margin is not comparable across FOVs, so no sub-tick crossing over a scope change.
                prevMargin.Clear();
                prevZoomFov = zoomFov;
            }

            var localFrame = localTrack.FrameAtOrBefore(t);
            var yaw = row.MouseYaw ?? row.Yaw;
            var pitch = row.MousePitch ?? row.Pitch;
            var localOk = row.IsAlive == true && row.X.HasValue && yaw.HasValue && pitch.HasValue && localFrame is not null;
            var spottedSet = localOk ? localFrame!.SpottedEnemyUserIds ?? Array.Empty<int>() : Array.Empty<int>();
            var eyePos = localOk
                ? new Vec3(row.X!.Value, row.Y!.Value, row.Z!.Value + FovGeometry.EyeHeight(row.IsDucking, eye))
                : default;

            foreach (var (uid, track, name) in tracks)
            {
                var spotted = spottedSet.Contains(uid);
                if (spotted && !spottedSince.ContainsKey(uid))
                {
                    spottedSince[uid] = t;
                    spottedHadFov[uid] = false;
                    spottedOnsets++;
                }
                else if (!spotted && spottedSince.ContainsKey(uid))
                {
                    CloseSpotted(uid);
                }

                var pose = localOk ? track.At(t) : null;
                if (pose is null || pose.IsAlive != true ||
                    (pose.TeamSide is not null && pose.TeamSide == localFrame!.TeamSide))
                {
                    visible.Remove(uid);
                    prevMargin.Remove(uid);
                    continue;
                }

                var proj = FovGeometry.Project(eyePos, pitch!.Value, yaw!.Value, pose.Eye(eye), viewDisplay);
                var inView = spotted && proj.InFov;
                if (inView && !visible.Contains(uid))
                {
                    var onsetTick = (double)t;
                    var trigger = "spotted";
                    if (spottedSince[uid] < t)
                    {
                        trigger = "fov_entry";
                        if (prevMargin.TryGetValue(uid, out var m0) && m0 > 0 && !double.IsInfinity(m0))
                        {
                            var m1 = proj.Margin;
                            onsetTick = t - 1 + m0 / (m0 - m1);
                        }
                    }

                    var (px, py, _) = viewDisplay.ProjectToMonitor(proj.TanRight, proj.TanUp);
                    int? seen = lastVisible.TryGetValue(uid, out var lv) ? lv : null;
                    var onsetMs = inputs.Sync.MsAtTick(onsetTick);
                    onsets.Add(new FovOnset(
                        t,
                        Math.Round(onsetTick, 4),
                        onsetMs,
                        uid,
                        inputs.SteamIdByUserId.TryGetValue(uid, out var sid) ? sid : null,
                        name,
                        inputs.RoundIndexAt(onsetTick),
                        trigger,
                        spottedSince[uid],
                        Math.Round(onsetMs - inputs.Sync.MsAtTick(spottedSince[uid]), 3),
                        seen,
                        row.IsScoped == true,
                        row.ActiveWeapon,
                        Math.Round((pose.Eye(eye) - eyePos).Length, 1),
                        Math.Round(proj.AngleOffAxisDeg, 3),
                        Math.Round(proj.YawOffsetDeg, 3),
                        Math.Round(proj.PitchOffsetDeg, 3),
                        Math.Round(px, 1),
                        Math.Round(py, 1),
                        zoomFov is null ? null : row.ZoomLevel ?? 1,
                        zoomFov));
                    spottedHadFov[uid] = true;
                }

                if (inView)
                {
                    visible.Add(uid);
                    lastVisible[uid] = t;
                }
                else
                {
                    visible.Remove(uid);
                }

                prevMargin[uid] = proj.Margin;
            }
        }

        foreach (var uid in spottedSince.Keys.ToList())
        {
            CloseSpotted(uid);
        }

        var shifts = onsets.Select(o => o.ShiftFromSpottedMs).OrderBy(x => x).ToList();
        return new FovOnsetResult(
            onsets,
            new FovOnsetComparison(
                MethodName,
                Math.Round(display.HorizontalFovDeg, 3),
                Math.Round(display.VerticalFovDeg, 3),
                "demo frames + 1 kHz mouse between frames",
                spottedOnsets,
                onsets.Count,
                neverInFov,
                onsets.Count(o => o.Trigger == "spotted"),
                onsets.Count(o => o.Trigger == "fov_entry"),
                onsets.Count(o => o.LocalScoped),
                Quantile(shifts, 0.5),
                Quantile(shifts, 0.9),
                onsets.Count == 0 ? null : Math.Round(onsets.Average(o => o.AngleOffAxisDeg), 3)));
    }

    private static FovOnsetResult Empty(MatchInputs inputs) =>
        new(Array.Empty<FovOnset>(), new FovOnsetComparison(
            MethodName, inputs.Display.HorizontalFovDeg, inputs.Display.VerticalFovDeg, "none", 0, 0, 0, 0, 0, 0, null, null, null));

    internal static double? Quantile(IReadOnlyList<double> sorted, double p)
    {
        if (sorted.Count == 0)
        {
            return null;
        }

        var pos = p * (sorted.Count - 1);
        var lo = (int)Math.Floor(pos);
        var hi = (int)Math.Ceiling(pos);
        return Math.Round(sorted[lo] + (sorted[hi] - sorted[lo]) * (pos - lo), 3);
    }
}
