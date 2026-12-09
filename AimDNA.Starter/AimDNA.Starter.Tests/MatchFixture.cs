namespace AimDNA.Starter.Tests;

/// <summary>Synthetic dem+log pair: 64 tick, QPC 10 MHz, tick 0 ↔ QPC 1 000 000, local player UserId 1.</summary>
internal static class MatchFixture
{
    public const double TickRate = 64d;
    public const long Freq = 10_000_000;
    public const long Qpc0 = 1_000_000;
    public const double QpcPerTick = Freq / TickRate;
    public const int LocalUserId = 1;
    public const string CvarsJson = "{\"GameCvars\":{\"sensitivity\":\"2.2\",\"m_yaw\":\"0.022\",\"m_pitch\":\"0.022\",\"zoom_sensitivity_ratio\":\"1\"}}";

    public static long QpcAtMs(double ms) => Qpc0 + (long)Math.Round(ms * Freq / 1000d);

    public static double TickAtMs(double ms) => ms * TickRate / 1000d;

    public static Cs2PlayerStateSample Frame(
        int tick,
        double yaw,
        double pitch = 0,
        int userId = LocalUserId,
        double x = 0,
        double y = 0,
        double z = 0,
        bool alive = true,
        bool scoped = false,
        bool ducking = false,
        string weapon = "weapon_ak47",
        string team = "CT",
        IReadOnlyList<int>? spotted = null,
        int? zoom = null) =>
        new(
            tick, $"p{userId}", null, x, y, z, pitch, yaw, 0, 0, ducking, false,
            IsScoped: scoped, IsAlive: alive, ActiveWeapon: weapon, TeamSide: team,
            UserId: userId, SpottedEnemyUserIds: spotted ?? Array.Empty<int>(), ZoomLevel: zoom);

    public static Cs2DemoParseResult Demo(
        IReadOnlyList<Cs2PlayerStateSample> samples,
        int endTick,
        IReadOnlyList<int>? roundStarts = null,
        IReadOnlyList<Cs2WeaponFireEvent>? fires = null,
        IReadOnlyList<Cs2CombatEvent>? combat = null,
        IReadOnlyList<Cs2EconomySnapshot>? economy = null,
        IReadOnlyList<Cs2RoundEndEvent>? roundEnds = null,
        IReadOnlyList<Cs2UtilityEvent>? utility = null) =>
        new(
            "synthetic.dem", DateTimeOffset.UnixEpoch, null, "de_test", null, null,
            endTick, endTick, endTick / TickRate, null,
            Array.Empty<Cs2DemoPlayer>(),
            roundStarts ?? new[] { 0 },
            fires ?? Array.Empty<Cs2WeaponFireEvent>(),
            samples,
            combat ?? Array.Empty<Cs2CombatEvent>(),
            Array.Empty<Cs2LocalPlayerHint>(),
            utility ?? Array.Empty<Cs2UtilityEvent>(),
            Array.Empty<Cs2ObjectiveEvent>(),
            Array.Empty<Cs2BehavioralProfileDemo>(),
            TickRate,
            EconomySnapshots: economy,
            RoundEndEvents: roundEnds);

    public static Cs2FusionResult Fused(bool syncPassed = true, int syncStartTick = 0) =>
        new(
            "synthetic.json", "synthetic.mll", null, DateTimeOffset.UnixEpoch, Freq, Guid.Empty,
            null, null, "de_test", 1, syncStartTick, TickRate, 0, Qpc0, QpcPerTick,
            "test", 50, 0, 0, 0, 0, 100, null, Array.Empty<FusedShotPair>(),
            SyncPassed: syncPassed, ExcludedFromRt: !syncPassed, LocalPlayerUserId: LocalUserId, LocalPlayerName: "p1");

    public static MouseFrame Report(double ms, int dx, int dy = 0, ushort buttons = 0) =>
        new(0, QpcAtMs(ms), 0, dx, dy, buttons, 0);

    public static MatchInputs Inputs(
        Cs2DemoParseResult demo,
        IReadOnlyList<MouseFrame> mouse,
        IReadOnlyList<KeyboardFrame>? keyboard = null,
        bool syncPassed = true,
        string? metadataJson = CvarsJson,
        DisplayProfile? display = null) =>
        MatchInputs.Create(demo, Fused(syncPassed), mouse, metadataJson, keyboard ?? Array.Empty<KeyboardFrame>(), display);

    /// <summary>
    /// 1 kHz mouse with dx(ms) counts per report, and local frames every 4 ticks whose yaw is the exact integral of
    /// that mouse input under the series bucket convention (frame N sees reports mapped ≤ N + BucketOffsetTicks).
    /// </summary>
    public static (List<MouseFrame> Mouse, List<Cs2PlayerStateSample> Frames) RotatingPlayer(
        int endTick,
        Func<int, int> dxAtMs,
        double yawSign = 1d,
        Func<int, bool>? frozenAtTick = null,
        double yawScale = 1d,
        string weapon = "weapon_ak47",
        Func<int, bool>? scopedAtTick = null,
        int zoomLevel = 1)
    {
        var yawPerCount = 2.2 * 0.022;
        var endMs = (int)((endTick + 4) * 1000 / TickRate);
        var mouse = new List<MouseFrame>();
        for (var ms = 1; ms <= endMs; ms++)
        {
            mouse.Add(Report(ms, dxAtMs(ms)));
        }

        var frames = new List<Cs2PlayerStateSample>();
        var yaw = 0d;
        var mi = 0;
        for (var t = 0; t <= endTick; t += 4)
        {
            var delta = 0d;
            while (mi < mouse.Count && TickAtMs(mi + 1) <= t + TickTimeSeries.BucketOffsetTicks)
            {
                var scaled = scopedAtTick?.Invoke(t) == true ? yawScale : 1d;
                delta += -mouse[mi].DeltaX * yawPerCount * yawSign * scaled;
                mi++;
            }

            if (frozenAtTick?.Invoke(t) != true)
            {
                yaw += delta;
            }

            var scoped = scopedAtTick?.Invoke(t) == true;
            frames.Add(Frame(t, AngleMath.WrapDeg(yaw), weapon: weapon, scoped: scoped, zoom: scoped ? zoomLevel : null));
        }

        return (mouse, frames);
    }
}
