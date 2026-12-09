using System.Collections.Concurrent;
using AimDNA.Ingest;

namespace AimDNA.Starter.Web;

/// <summary>Jedna linijka killfeedu w stylu CS2: zabójca, broń z ikonami modyfikatorów, ofiara.</summary>
internal sealed record KillfeedEntryDto(
    string Attacker,
    string? AttackerSide,
    string? WeaponIcon,
    string WeaponLabel,
    bool Headshot,
    bool Wallbang,
    bool NoScope,
    bool ThroughSmoke,
    bool AttackerBlind,
    string Victim,
    string? VictimSide,
    double T);

/// <summary>Najlepsza akcja meczu: runda z największą liczbą zabójstw gracza (remis: więcej HS, krótszy czas).</summary>
internal sealed record BestPlayDto(int Round, int Kills, int Headshots, double SpanSec, IReadOnlyList<KillfeedEntryDto> Feed);

/// <summary>
/// Skok drżenia ręki w rundzie: okno 0,5 s, w którym wysokoczęstotliwościowa składowa ruchu myszy (RMS po odjęciu
/// średniej kroczącej) była wyraźnie powyżej Twojej normy z tego meczu (mediana wszystkich okien). Do tego stan rundy
/// w tej sekundzie (ilu wrogów i sojuszników żyło, ile miałeś HP), żeby było widać, jakie to było starcie.
/// </summary>
internal sealed record PeakStressDto(int Round, double T, double Ratio, int Enemies, int Mates, int Hp);

/// <summary>Runda, w której gracz został sam przeciwko co najmniej jednemu wrogowi (1vX).</summary>
internal sealed record ClutchRoundDto(int Round, int Enemies, bool Won, int Kills, double StartT);

internal sealed record MatchMomentsDto(
    PeakStressDto? PeakStress,
    BestPlayDto? BestPlay,
    IReadOnlyList<ClutchRoundDto> Clutches,
    IReadOnlyList<PeakStressDto>? StressByRound = null)
{
    /// <summary>Znaczniki skoków drżenia na osi czasu (najwyżej jeden na rundę; pusto bez logu myszy).</summary>
    public IReadOnlyList<PeakStressDto> RoundStress => StressByRound ?? Array.Empty<PeakStressDto>();
}

/// <summary>Punkt mini-heatmapy na kafelku meczu, w pikselach radaru 1024×1024.</summary>
internal readonly record struct MiniHeatPoint(short X, short Y, bool Kill);

/// <summary>
/// Momenty meczu do „detali CS2” na dashboardzie: Peak Stress, killfeed najlepszej akcji i clutche. Liczone raz na mecz
/// (wynik w pamięci po znaczniku meczu), z tych samych zdarzeń dema co oś czasu rund.
/// </summary>
internal sealed class MatchMomentsService
{
    private const string T = "Terrorist";
    private const string CT = "CounterTerrorist";

    private readonly FeaturesCatalogService _catalog;
    private readonly CsIconCatalog _icons;
    private readonly ConcurrentDictionary<string, (string Stamp, MatchMomentsDto Moments)> _cache = new();

    public MatchMomentsService(FeaturesCatalogService catalog, CsIconCatalog icons)
    {
        _catalog = catalog;
        _icons = icons;
    }

    public MatchMomentsDto? Get(string sessionId)
    {
        var bundle = _catalog.GetBundle(sessionId);
        if (bundle?.Parsed is null || bundle.Features.LocalPlayerSteamId is not { } local)
        {
            return null;
        }

        if (_cache.TryGetValue(sessionId, out var hit) && hit.Stamp == bundle.Stamp)
        {
            return hit.Moments;
        }

        ReplayTrack? track = null;
        try
        {
            track = _catalog.GetReplayTrack(sessionId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Bez śladu myszy nie ma znaczników drżenia; reszta momentów liczy się z dema.
        }

        var moments = Compute(bundle.Parsed, local, _icons.Weapon, track);
        _cache[sessionId] = (bundle.Stamp, moments);
        return moments;
    }

    /// <summary>Czysta funkcja (testowalna): momenty meczu lokalnego gracza z dema.</summary>
    public static MatchMomentsDto Compute(ParsedDemoMinimalJson demo, ulong localSteam, Func<string?, string?>? weaponIcon = null,
        ReplayTrack? track = null)
    {
        var tickRate = demo.TickRate > 0 ? demo.TickRate : 64d;
        var starts = demo.RoundStartTicks ?? new List<int>();
        var deathsAndHurts = (demo.CombatEvents ?? new List<ParsedCombatJson>())
            .Where(e => e.EventType is "player_death" or "player_hurt")
            .OrderBy(e => e.Tick)
            .ToList();

        BestPlayDto? best = null;
        var clutches = new List<ClutchRoundDto>();
        var stress = new List<PeakStressDto>();
        var tremor = TremorWindows(track, tickRate);

        foreach (var end in (demo.RoundEndEvents ?? new List<ParsedRoundEndJson>()).OrderBy(e => e.RoundIndex))
        {
            var number = end.RoundIndex;
            var snapshot = demo.EconomySnapshots?.FirstOrDefault(s => s.RoundIndex == number);
            var t0 = snapshot?.Tick ?? (number >= 1 && number <= starts.Count ? starts[number - 1] : 0);
            var t1 = end.Tick;
            if (t1 <= t0 || snapshot?.PlayerEconomy is not { Count: > 0 } entries)
            {
                continue;
            }

            var teamBySteam = new Dictionary<ulong, string>();
            var teamByUser = new Dictionary<int, string>();
            foreach (var e in entries.Where(e => e.Team is T or CT))
            {
                if (e.SteamId > 0)
                {
                    teamBySteam[e.SteamId] = e.Team!;
                }

                if (e.UserId != 0)
                {
                    teamByUser[e.UserId] = e.Team!;
                }
            }

            if (!teamBySteam.TryGetValue(localSteam, out var localSide))
            {
                continue;
            }

            var enemySide = localSide == T ? CT : T;
            string? TeamOf(int? user, ulong? steam) =>
                user is int u && teamByUser.TryGetValue(u, out var tu) ? tu
                : steam is > 0 && teamBySteam.TryGetValue(steam.Value, out var ts) ? ts
                : null;

            var alive = new Dictionary<string, HashSet<ulong>>
            {
                [T] = teamBySteam.Where(p => p.Value == T).Select(p => p.Key).ToHashSet(),
                [CT] = teamBySteam.Where(p => p.Value == CT).Select(p => p.Key).ToHashSet(),
            };

            double At(int tick) => Math.Round((tick - t0) / tickRate, 1);
            var hp = 100;
            var localAlive = true;
            var feed = new List<KillfeedEntryDto>();
            var headshots = 0;
            ClutchRoundDto? clutch = null;
            var clutchKills = 0;

            // Najsilniejsze okno drżenia w tej rundzie (gracz żywy); stan rundy zapisujemy, gdy pętla zdarzeń je minie.
            var spike = tremor.Peak(t0, t1);
            PeakStressDto? roundStress = null;

            void CaptureStress(int beforeTick)
            {
                if (spike is not { } sp || roundStress is not null || beforeTick <= sp.Tick)
                {
                    return;
                }

                roundStress = new PeakStressDto(number, At(sp.Tick), Math.Round(sp.Ratio, 2),
                    alive[enemySide].Count, Math.Max(0, alive[localSide].Count - 1), Math.Max(0, hp));
            }

            foreach (var e in deathsAndHurts)
            {
                if (e.Tick < t0 || e.Tick > t1)
                {
                    continue;
                }

                CaptureStress(e.Tick);

                if (e.EventType == "player_hurt")
                {
                    if (e.VictimSteamId == localSteam && localAlive)
                    {
                        hp -= e.Damage ?? 0;
                    }

                    continue;
                }

                // player_death
                if (e.VictimSteamId is > 0)
                {
                    foreach (var set in alive.Values)
                    {
                        set.Remove(e.VictimSteamId.Value);
                    }
                }

                var attackerTeam = TeamOf(e.AttackerUserId, e.AttackerSteamId);
                var victimTeam = TeamOf(e.VictimUserId, e.VictimSteamId);
                if (e.AttackerSteamId == localSteam && e.VictimSteamId != localSteam && victimTeam != localSide)
                {
                    if (e.IsHeadshot == true)
                    {
                        headshots++;
                    }

                    if (clutch is not null)
                    {
                        clutchKills++;
                    }

                    feed.Add(new KillfeedEntryDto(
                        e.AttackerName ?? "Ty",
                        SideShort(attackerTeam ?? localSide),
                        weaponIcon?.Invoke(e.Weapon),
                        MatchEventsService.WeaponLabel(e.Weapon),
                        e.IsHeadshot == true,
                        e.IsWallbang == true,
                        e.IsNoScope == true,
                        e.IsThroughSmoke == true,
                        e.AttackerBlind == true,
                        e.VictimName ?? "—",
                        SideShort(victimTeam ?? enemySide),
                        At(e.Tick)));
                }

                if (e.VictimSteamId == localSteam)
                {
                    localAlive = false;
                }

                if (localAlive && clutch is null && alive[localSide].Count == 1 && alive[enemySide].Count > 0)
                {
                    clutch = new ClutchRoundDto(number, alive[enemySide].Count, false, 0, At(e.Tick));
                }
            }

            CaptureStress(int.MaxValue);
            if (roundStress is not null)
            {
                stress.Add(roundStress);
            }

            if (clutch is not null)
            {
                clutches.Add(clutch with { Won = end.Winner == localSide, Kills = clutchKills });
            }

            if (feed.Count > 0)
            {
                var span = feed.Count > 1 ? feed[^1].T - feed[0].T : 0;
                var candidate = new BestPlayDto(number, feed.Count, headshots, Math.Round(span, 1), feed);
                if (best is null
                    || candidate.Kills > best.Kills
                    || (candidate.Kills == best.Kills && candidate.Headshots > best.Headshots)
                    || (candidate.Kills == best.Kills && candidate.Headshots == best.Headshots && candidate.SpanSec < best.SpanSec))
                {
                    best = candidate;
                }
            }
        }

        var peak = stress.OrderByDescending(x => x.Ratio).FirstOrDefault();
        return new MatchMomentsDto(peak, best, clutches, stress);
    }

    /// <summary>Próg „wyraźnie powyżej normy”: okno co najmniej 1,8× mediany meczu.</summary>
    public const double StressRatioThreshold = 1.8;

    internal readonly record struct TremorSpike(int Tick, double Ratio);

    /// <summary>Okna RMS drżenia z całego meczu i norma (mediana); <see cref="Peak"/> szuka skoku w zakresie ticków.</summary>
    internal sealed class Tremor
    {
        private readonly int[] _ticks;
        private readonly double[] _rms;
        private readonly double _baseline;

        public Tremor(int[] ticks, double[] rms, double baseline)
        {
            _ticks = ticks;
            _rms = rms;
            _baseline = baseline;
        }

        public static readonly Tremor Empty = new(Array.Empty<int>(), Array.Empty<double>(), 0);

        public TremorSpike? Peak(int fromTick, int toTick)
        {
            if (_baseline <= 0)
            {
                return null;
            }

            var bestI = -1;
            for (var i = 0; i < _ticks.Length; i++)
            {
                if (_ticks[i] < fromTick || _ticks[i] > toTick || double.IsNaN(_rms[i]))
                {
                    continue;
                }

                if (bestI < 0 || _rms[i] > _rms[bestI])
                {
                    bestI = i;
                }
            }

            if (bestI < 0)
            {
                return null;
            }

            var ratio = _rms[bestI] / _baseline;
            return ratio >= StressRatioThreshold ? new TremorSpike(_ticks[bestI], ratio) : null;
        }
    }

    /// <summary>
    /// Drżenie z ruchu myszy: składowa wysokoczęstotliwościowa (próbka minus średnia z 3 sąsiednich) w stopniach,
    /// RMS w oknie ~0,5 s, tylko gdy gracz żyje. Zamaszyste flicki mają małą składową wysokoczęstotliwościową,
    /// więc nie zawyżają wyniku tak jak drgania.
    /// </summary>
    internal static Tremor TremorWindows(ReplayTrack? track, double tickRate)
    {
        if (track is null || track.Count < 16)
        {
            return Tremor.Empty;
        }

        var n = track.Count;
        var hf2 = new double[n];
        for (var i = 1; i < n - 1; i++)
        {
            double Res(List<int> v) => (v[i] - (v[i - 1] + v[i] + v[i + 1]) / 3d) / 100d;
            var ry = Res(track.MouseYaw);
            var rp = Res(track.MousePitch);
            hf2[i] = ry * ry + rp * rp;
        }

        var stride = Math.Max(1, track.Stride);
        var w = Math.Max(4, (int)Math.Round(0.5 * tickRate / stride));
        var ticks = track.Tick.ToArray();
        var rms = new double[n];
        double sum = 0;
        var valid = 0;
        var values = new List<double>(n);
        for (var i = 0; i < n; i++)
        {
            var alive = track.Alive[i] != 0;
            sum += alive ? hf2[i] : 0;
            valid += alive ? 1 : 0;
            if (i >= w)
            {
                var j = i - w;
                if (track.Alive[j] != 0)
                {
                    sum -= hf2[j];
                    valid--;
                }
            }

            if (i + 1 < w || valid < w || !alive)
            {
                rms[i] = double.NaN;
                continue;
            }

            rms[i] = Math.Sqrt(Math.Max(0, sum) / valid);
            values.Add(rms[i]);
        }

        if (values.Count < 8)
        {
            return Tremor.Empty;
        }

        values.Sort();
        var median = values[values.Count / 2];
        return new Tremor(ticks, rms, median);
    }

    /// <summary>
    /// Do 48 punktów (zabójstwa i śmierci gracza) w pikselach radaru — tyle wystarcza na kafelek 120 px,
    /// a SVG z kilkudziesięcioma kółkami nie obciąża listy meczów.
    /// </summary>
    public static IReadOnlyList<MiniHeatPoint> MiniHeat(ParsedDemoMinimalJson demo, ulong localSteam, MapAssetDto map, int max = 48)
    {
        var points = new List<MiniHeatPoint>();
        if (map.Scale <= 0)
        {
            return points;
        }

        foreach (var e in demo.CombatEvents ?? new List<ParsedCombatJson>())
        {
            if (e.EventType != "player_death")
            {
                continue;
            }

            double? x = null, y = null;
            var kill = false;
            if (e.AttackerSteamId == localSteam && e.VictimSteamId != localSteam)
            {
                (x, y, kill) = (e.AttackerX, e.AttackerY, true);
            }
            else if (e.VictimSteamId == localSteam)
            {
                (x, y) = (e.VictimX, e.VictimY);
            }

            if (x is not { } wx || y is not { } wy)
            {
                continue;
            }

            var px = (wx - map.PosX) / map.Scale;
            var py = (map.PosY - wy) / map.Scale;
            if (px is < 0 or > 1024 || py is < 0 or > 1024)
            {
                continue;
            }

            points.Add(new MiniHeatPoint((short)Math.Round(px), (short)Math.Round(py), kill));
        }

        if (points.Count <= max)
        {
            return points;
        }

        // Równomierne próbkowanie zamiast obcinania końca meczu.
        var step = points.Count / (double)max;
        return Enumerable.Range(0, max).Select(i => points[(int)(i * step)]).ToList();
    }

    private static string? SideShort(string? team) => team switch
    {
        T => "T",
        CT => "CT",
        _ => null,
    };
}
