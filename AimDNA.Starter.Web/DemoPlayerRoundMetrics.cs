namespace AimDNA.Starter.Web;

/// <summary>
/// Per-player KAST / opening / clutch from parsed demo events (no Go parser changes).
/// Mirrors the local-player logic in Starter RoleFeatureCalculator for the whole scoreboard.
/// </summary>
internal static class DemoPlayerRoundMetrics
{
    public const double TradeWindowSeconds = 5d;

    internal sealed record PlayerMetrics(
        ulong SteamId,
        int Rounds,
        int Kills,
        int Deaths,
        int Assists,
        int KastRounds,
        int OpeningKills,
        int OpeningDeaths,
        int ClutchWins,
        int ClutchKills)
    {
        public double? KastRate => Rounds > 0 ? KastRounds / (double)Rounds : null;
    }

    public static IReadOnlyDictionary<ulong, PlayerMetrics> Compute(ParsedDemoMinimalJson demo)
    {
        var snaps = demo.EconomySnapshots;
        var ends = demo.RoundEndEvents;
        if (snaps is not { Count: > 0 } || ends is not { Count: > 0 })
        {
            return new Dictionary<ulong, PlayerMetrics>();
        }

        var tickRate = demo.TickRate > 0 ? demo.TickRate : 64d;
        var tradeTicks = (int)Math.Round(TradeWindowSeconds * tickRate);
        var combat = (demo.CombatEvents ?? new List<ParsedCombatJson>())
            .Where(e => e.EventType is "player_death" or "player_hurt")
            .OrderBy(e => e.Tick)
            .ToList();
        var deathsAll = combat.Where(e => e.EventType == "player_death").ToList();

        const string T = "Terrorist";
        const string CT = "CounterTerrorist";

        var acc = new Dictionary<ulong, Acc>();

        Acc Get(ulong steam)
        {
            if (!acc.TryGetValue(steam, out var a))
            {
                a = new Acc(steam);
                acc[steam] = a;
            }

            return a;
        }

        foreach (var snapshot in snaps.OrderBy(s => s.RoundIndex))
        {
            var end = ends.FirstOrDefault(e => e.RoundIndex == snapshot.RoundIndex);
            if (end is null || snapshot.PlayerEconomy is null)
            {
                continue;
            }

            var entries = snapshot.PlayerEconomy
                .Where(p => p.Team is T or CT && p.SteamId > 0)
                .ToList();
            if (entries.Count == 0)
            {
                continue;
            }

            var teamBySteam = entries.ToDictionary(e => e.SteamId, e => e.Team!);
            var teamByUser = entries.Where(e => e.UserId != 0).GroupBy(e => e.UserId)
                .ToDictionary(g => g.Key, g => g.First().Team!);

            string? TeamOf(int? userId, ulong? steam) =>
                userId is int u && teamByUser.TryGetValue(u, out var tu) ? tu
                : steam is > 0 && teamBySteam.TryGetValue(steam.Value, out var ts) ? ts
                : null;

            bool SamePlayer(int? userA, ulong? steamA, int? userB, ulong? steamB)
            {
                if (userA.HasValue && userB.HasValue)
                {
                    return userA.Value == userB.Value;
                }

                return steamA is > 0 && steamA == steamB;
            }

            var t0 = snapshot.Tick;
            var t1 = end.Tick;
            if (t1 <= t0)
            {
                continue;
            }

            var roundDeaths = deathsAll.Where(e => e.Tick >= t0 && e.Tick <= t1).OrderBy(e => e.Tick).ToList();
            var firstKill = roundDeaths.FirstOrDefault(e =>
                !string.IsNullOrWhiteSpace(e.AttackerName)
                && e.AttackerUserId != e.VictimUserId
                && TeamOf(e.VictimUserId, e.VictimSteamId) is { } vt
                && TeamOf(e.AttackerUserId, e.AttackerSteamId) is { } at
                && vt != at);

            var alive = new Dictionary<string, HashSet<ulong>>
            {
                [T] = entries.Where(e => e.Team == T).Select(e => e.SteamId).ToHashSet(),
                [CT] = entries.Where(e => e.Team == CT).Select(e => e.SteamId).ToHashSet()
            };

            var clutchArmed = new HashSet<ulong>();
            var clutchKills = new Dictionary<ulong, int>();
            var clutchEnemyCount = new Dictionary<ulong, int>();

            foreach (var e in entries)
            {
                Get(e.SteamId).Rounds++;
            }

            if (firstKill?.AttackerSteamId is > 0)
            {
                Get(firstKill.AttackerSteamId.Value).OpeningKills++;
            }

            if (firstKill?.VictimSteamId is > 0)
            {
                Get(firstKill.VictimSteamId.Value).OpeningDeaths++;
            }

            foreach (var d in roundDeaths)
            {
                if (d.VictimSteamId is > 0)
                {
                    Get(d.VictimSteamId.Value).Deaths++;
                    foreach (var set in alive.Values)
                    {
                        set.Remove(d.VictimSteamId.Value);
                    }
                }

                if (d.AttackerSteamId is > 0
                    && d.VictimSteamId != d.AttackerSteamId
                    && TeamOf(d.AttackerUserId, d.AttackerSteamId) is { } atkTeam
                    && TeamOf(d.VictimUserId, d.VictimSteamId) is { } vicTeam
                    && atkTeam != vicTeam)
                {
                    Get(d.AttackerSteamId.Value).Kills++;
                    if (clutchArmed.Contains(d.AttackerSteamId.Value))
                    {
                        clutchKills[d.AttackerSteamId.Value] =
                            clutchKills.GetValueOrDefault(d.AttackerSteamId.Value) + 1;
                    }
                }

                if (d.AssisterSteamId is > 0 && d.AssisterSteamId != d.AttackerSteamId)
                {
                    Get(d.AssisterSteamId.Value).Assists++;
                }

                foreach (var team in new[] { T, CT })
                {
                    var enemy = team == T ? CT : T;
                    if (alive[team].Count != 1 || alive[enemy].Count <= 0)
                    {
                        continue;
                    }

                    var lone = alive[team].First();
                    if (clutchArmed.Add(lone))
                    {
                        clutchEnemyCount[lone] = alive[enemy].Count;
                    }
                }
            }

            foreach (var steam in clutchArmed)
            {
                if (!teamBySteam.TryGetValue(steam, out var team))
                {
                    continue;
                }

                var a = Get(steam);
                a.ClutchKills += clutchKills.GetValueOrDefault(steam);
                if (end.Winner == team)
                {
                    a.ClutchWins++;
                }
            }

            foreach (var e in entries)
            {
                var steam = e.SteamId;
                var team = e.Team!;
                var localDeath = roundDeaths.FirstOrDefault(d => d.VictimSteamId == steam);
                var survived = localDeath is null;
                var roundKills = roundDeaths.Count(d =>
                    d.AttackerSteamId == steam
                    && d.VictimSteamId != steam
                    && TeamOf(d.VictimUserId, d.VictimSteamId) is { } vt
                    && vt != team);
                var assisted = roundDeaths.Any(d => d.AssisterSteamId == steam && d.AttackerSteamId != steam);

                var tradedDeath = false;
                if (localDeath is not null)
                {
                    tradedDeath = roundDeaths.Any(k =>
                        k.Tick > localDeath.Tick
                        && k.Tick - localDeath.Tick <= tradeTicks
                        && !string.IsNullOrWhiteSpace(k.AttackerName)
                        && TeamOf(k.AttackerUserId, k.AttackerSteamId) == team
                        && k.AttackerSteamId != steam
                        && SamePlayer(k.VictimUserId, k.VictimSteamId, localDeath.AttackerUserId, localDeath.AttackerSteamId));
                }

                if (roundKills > 0 || assisted || survived || tradedDeath)
                {
                    Get(steam).KastRounds++;
                }
            }
        }

        return acc.ToDictionary(
            kv => kv.Key,
            kv => new PlayerMetrics(
                kv.Key,
                kv.Value.Rounds,
                kv.Value.Kills,
                kv.Value.Deaths,
                kv.Value.Assists,
                kv.Value.KastRounds,
                kv.Value.OpeningKills,
                kv.Value.OpeningDeaths,
                kv.Value.ClutchWins,
                kv.Value.ClutchKills));
    }

    private sealed class Acc(ulong steamId)
    {
        public ulong SteamId { get; } = steamId;
        public int Rounds;
        public int Kills;
        public int Deaths;
        public int Assists;
        public int KastRounds;
        public int OpeningKills;
        public int OpeningDeaths;
        public int ClutchWins;
        public int ClutchKills;
    }
}
