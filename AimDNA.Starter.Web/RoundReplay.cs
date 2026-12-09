using System.Collections.Concurrent;
using AimDNA.Ingest;

namespace AimDNA.Starter.Web;

/// <summary>One sample column set for the replay canvas (seconds from round start, world units, degrees).</summary>
internal sealed record ReplayTrackDto(
    IReadOnlyList<double> T,
    IReadOnlyList<int?> X,
    IReadOnlyList<int?> Y,
    IReadOnlyList<int?> Z,
    IReadOnlyList<double?> Yaw,
    IReadOnlyList<double?> Pitch,
    IReadOnlyList<double> MouseYaw,
    IReadOnlyList<double> MousePitch,
    IReadOnlyList<int> Clicks,
    IReadOnlyList<int?> Alive);

/// <summary>A point event on the replay. X/Y is where it happened (attacker for a kill); X2/Y2 the other end.</summary>
internal sealed record ReplayEventDto(
    string Kind,
    double T,
    int? X,
    int? Y,
    int? Z,
    int? X2,
    int? Y2,
    string Label,
    ReplayKillfeedDto? Kf = null);

/// <summary>Wiersz killfeedu CS2 dla zgonu w rundzie (pop-up na replayu 2D). WeaponSvg: lokalna ikona /icons/cs/w/*.svg.</summary>
internal sealed record ReplayKillfeedDto(
    string Attacker,
    string? AttackerSide,
    string? WeaponSvg,
    string Weapon,
    bool Headshot,
    bool Wallbang,
    bool NoScope,
    bool Smoke,
    bool Blind,
    string Victim,
    string? VictimSide,
    bool Local);

internal sealed record ReplayNadeDto(string Layer, double T, IReadOnlyList<double[]> Points);

internal sealed record RoundReplayDto(
    int Round,
    string? Result,
    string? Side,
    double DurationSec,
    MapAssetDto? Map,
    WingmanCropRect? Crop,
    bool SyncPassed,
    string? SyncStatus,
    ReplayTrackDto? Track,
    IReadOnlyList<ReplayEventDto> Events,
    IReadOnlyList<ReplayNadeDto> Nades);

/// <summary>
/// Data for the 2D round replay: the analysed player's movement + mouse track (<see cref="ReplayTrack"/>)
/// cut to the round window, plus kills, deaths, shots and grenade flights from the parsed demo.
/// The round window matches <see cref="MatchEventsService"/> (freeze-end snapshot → round end).
/// </summary>
internal sealed class RoundReplayService
{
    private readonly FeaturesCatalogService _catalog;
    private readonly FeatureDashboardService _dashboard;
    private readonly MatchEventsService _events;
    private readonly CsIconCatalog? _icons;
    private readonly ConcurrentDictionary<string, (string Stamp, ReplayTrack? Track)> _tracks = new();

    public RoundReplayService(FeaturesCatalogService catalog, FeatureDashboardService dashboard, MatchEventsService events,
        CsIconCatalog? icons = null)
    {
        _icons = icons;
        _catalog = catalog;
        _dashboard = dashboard;
        _events = events;
    }

    public bool HasMovementTrack(string sessionId) => Track(sessionId) is { Count: > 0 };

    public RoundReplayDto? GetReplay(string sessionId, int round)
    {
        var bundle = _catalog.GetBundle(sessionId);
        var p = bundle?.Parsed;
        var local = bundle?.Features.LocalPlayerSteamId;
        if (bundle is null || p is null || local is null)
        {
            return null;
        }

        var summary = _events.GetRounds(sessionId).FirstOrDefault(r => r.Round == round);
        var end = p.RoundEndEvents?.FirstOrDefault(e => e.RoundIndex == round);
        if (summary is null || end is null)
        {
            return null;
        }

        var tickRate = p.TickRate > 0 ? p.TickRate : 64;
        var starts = p.RoundStartTicks ?? new List<int>();
        var t0 = p.EconomySnapshots?.FirstOrDefault(s => s.RoundIndex == round)?.Tick
                 ?? (round >= 1 && round <= starts.Count ? starts[round - 1] : 0);
        var t1 = end.Tick;
        if (t1 <= t0)
        {
            return null;
        }

        double At(int tick) => Math.Round((tick - t0) / tickRate, 3);
        bool In(int tick) => tick >= t0 && tick <= t1;

        // Strony graczy w tej rundzie (snapshot ekonomii po freeze time) — kolory nicków w killfeedzie.
        var sideBySteam = new Dictionary<ulong, string>();
        var sideByUser = new Dictionary<int, string>();
        foreach (var pe in p.EconomySnapshots?.FirstOrDefault(s => s.RoundIndex == round)?.PlayerEconomy ?? new())
        {
            var side = pe.Team switch { "Terrorist" => "T", "CounterTerrorist" => "CT", _ => null };
            if (side is null)
            {
                continue;
            }

            if (pe.SteamId > 0)
            {
                sideBySteam[pe.SteamId] = side;
            }

            if (pe.UserId != 0)
            {
                sideByUser[pe.UserId] = side;
            }
        }

        string? SideOf(int? user, ulong? steam) =>
            user is int u && sideByUser.TryGetValue(u, out var su) ? su
            : steam is > 0 && sideBySteam.TryGetValue(steam.Value, out var ss) ? ss
            : null;

        ReplayKillfeedDto Feed(ParsedCombatJson e)
        {
            var icon = _icons?.Weapon(e.Weapon);
            var svg = icon is { Length: > 5 } && icon.StartsWith("ic-w-", StringComparison.Ordinal) ? $"/icons/cs/w/{icon[5..]}.svg" : null;
            return new ReplayKillfeedDto(
                e.AttackerName ?? (e.AttackerSteamId is > 0 ? "—" : "świat"),
                SideOf(e.AttackerUserId, e.AttackerSteamId),
                svg,
                MatchEventsService.WeaponLabel(e.Weapon),
                e.IsHeadshot == true,
                e.IsWallbang == true,
                e.IsNoScope == true,
                e.IsThroughSmoke == true,
                e.AttackerBlind == true,
                e.VictimName ?? "—",
                SideOf(e.VictimUserId, e.VictimSteamId),
                e.AttackerSteamId == local || e.VictimSteamId == local);
        }

        var events = new List<ReplayEventDto>();
        foreach (var e in p.CombatEvents ?? new List<ParsedCombatJson>())
        {
            if (e.EventType != "player_death" || !In(e.Tick))
            {
                continue;
            }

            var hs = e.IsHeadshot == true ? " (HS)" : "";
            if (e.AttackerSteamId == local && e.VictimSteamId != local)
            {
                events.Add(new ReplayEventDto("kill", At(e.Tick), P(e.AttackerX), P(e.AttackerY), P(e.AttackerZ),
                    P(e.VictimX), P(e.VictimY), $"Zabójstwo{hs}: {e.VictimName ?? "—"}", Feed(e)));
            }
            else if (e.VictimSteamId == local)
            {
                events.Add(new ReplayEventDto("death", At(e.Tick), P(e.VictimX), P(e.VictimY), P(e.VictimZ),
                    P(e.AttackerX), P(e.AttackerY), $"Śmierć{hs}: zabił {e.AttackerName ?? "—"}", Feed(e)));
            }
            else
            {
                events.Add(new ReplayEventDto("other_death", At(e.Tick), P(e.VictimX), P(e.VictimY), P(e.VictimZ),
                    null, null, $"{e.AttackerName ?? "—"} → {e.VictimName ?? "—"}", Feed(e)));
            }
        }

        foreach (var f in p.WeaponFireEvents ?? new List<ParsedFireJson>())
        {
            if (f.SteamId != local || !In(f.Tick) || IsUtility(f.Weapon))
            {
                continue;
            }

            events.Add(new ReplayEventDto("shot", At(f.Tick), P(f.X), P(f.Y), P(f.Z), null, null,
                (f.Weapon ?? "").Replace("weapon_", "", StringComparison.OrdinalIgnoreCase)));
        }

        foreach (var o in p.ObjectiveEvents ?? new List<ParsedObjectiveJson>())
        {
            if (!In(o.Tick))
            {
                continue;
            }

            var label = o.EventType switch
            {
                "bomb_planted" => "Bomba podłożona",
                "bomb_defused" => "Bomba rozbrojona",
                "bomb_exploded" => "Wybuch bomby",
                _ => null
            };
            if (label is not null)
            {
                events.Add(new ReplayEventDto("bomb", At(o.Tick), null, null, null, null, null,
                    o.Site is { Length: > 0 } site ? $"{label} ({site})" : label));
            }
        }

        var nades = GrenadeRadar.BuildTrajectories(
                (p.GrenadeEvents ?? new List<ParsedGrenadeJson>())
                .Where(g => g.ThrowerSteamId == local && In(g.Tick))
                .Select(g => new GrenadeThrowOrPath(g.EventType, g.Tick, g.GrenadeType, g.ThrowerSteamId, g.ThrowerName,
                    g.Trajectory?.Select(t => new GrenadePathPoint(t.X, t.Y, t.Z, t.Tick)).ToList())),
                tick => In(tick) ? round : null)
            .Where(n => n.Points.Count > 1)
            .Select(n => new ReplayNadeDto(
                n.Layer,
                At(n.Points[0].Tick ?? t0),
                n.Points.Select(pt => new[] { At(pt.Tick ?? t0), Math.Round(pt.X), Math.Round(pt.Y) }).ToList()))
            .ToList();

        var map = _events.GetMap(sessionId);
        var crop = GameModeLabels.IsWingman(_dashboard.GetGameMode(sessionId)) && map?.WingmanCrop is { IsValid: true } c ? c : null;
        var session = _catalog.GetSummaries().FirstOrDefault(s => s.Id == sessionId);

        return new RoundReplayDto(
            round,
            summary.Result,
            summary.Side,
            Math.Round((t1 - t0) / tickRate, 2),
            map,
            crop,
            session?.SyncPassed ?? bundle.Features.SyncPassed,
            session?.SyncStatus,
            BuildTrack(Track(sessionId), t0, t1, tickRate),
            events.OrderBy(e => e.T).ToList(),
            nades);
    }

    private ReplayTrack? Track(string sessionId)
    {
        var bundle = _catalog.GetBundle(sessionId);
        if (bundle is null)
        {
            return null;
        }

        if (_tracks.TryGetValue(sessionId, out var hit) && hit.Stamp == bundle.Stamp)
        {
            return hit.Track;
        }

        ReplayTrack? track;
        try
        {
            track = _catalog.GetReplayTrack(sessionId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            track = null;
        }

        _tracks[sessionId] = (bundle.Stamp, track);
        return track;
    }

    private static ReplayTrackDto? BuildTrack(ReplayTrack? full, int t0, int t1, double tickRate)
    {
        if (full is null)
        {
            return null;
        }

        var s = full.Slice(t0, t1);
        if (s.Count == 0 || s.X.All(x => x is null))
        {
            return null;
        }

        return new ReplayTrackDto(
            s.Tick.Select(t => Math.Round((t - t0) / tickRate, 3)).ToList(),
            s.X,
            s.Y,
            s.Z,
            s.Yaw.Select(v => v / 10d).ToList(),
            s.Pitch.Select(v => v / 10d).ToList(),
            s.MouseYaw.Select(v => v / 100d).ToList(),
            s.MousePitch.Select(v => v / 100d).ToList(),
            s.Clicks,
            s.Alive);
    }

    private static bool IsUtility(string? weapon) =>
        weapon is null || weapon.Contains("grenade", StringComparison.OrdinalIgnoreCase) ||
        weapon.Contains("flashbang", StringComparison.OrdinalIgnoreCase) ||
        weapon.Contains("molotov", StringComparison.OrdinalIgnoreCase) ||
        weapon.Contains("decoy", StringComparison.OrdinalIgnoreCase) ||
        weapon.Contains("knife", StringComparison.OrdinalIgnoreCase) ||
        weapon.Contains("c4", StringComparison.OrdinalIgnoreCase);

    private static int? P(double? v) => v is { } d && double.IsFinite(d) ? (int)Math.Round(d) : null;
}
