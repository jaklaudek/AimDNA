namespace AimDNA.Ingest;

/// <summary>
/// Team buy classes and CS2 loss-bonus tracker for dashboard timeline (Phase 3).
/// Thresholds match <see cref="EconomyConfig"/> defaults; semi-buy maps to UI label "force".
/// </summary>
public static class TeamEconomy
{
    public const string Pistol = "pistol";
    public const string Eco = "eco";
    public const string SemiEco = "semi_eco";
    public const string Force = "force";
    public const string FullBuy = "full_buy";

    public const int EcoMaxEquipment = 1000;
    public const int SemiEcoMaxEquipment = 2000;
    public const int FullBuyMinEquipment = 3900;

    /// <summary>Loss bonus ($) paid at round start after N consecutive losses (CS2 MR12 table).</summary>
    public static readonly int[] LossBonusTable = { 1400, 1900, 2400, 2900, 3400 };

    public static int LossBonusAfterLosses(int consecutiveLosses) =>
        consecutiveLosses <= 0 ? 0 : LossBonusTable[Math.Min(consecutiveLosses, LossBonusTable.Length) - 1];

    /// <summary>Classify mean per-player equipment at freeze-time end. Mid band → force (UI).</summary>
    public static string ClassifyTeamBuy(double meanEquipment, bool pistol) =>
        pistol ? Pistol
        : meanEquipment < EcoMaxEquipment ? Eco
        : meanEquipment < SemiEcoMaxEquipment ? SemiEco
        : meanEquipment < FullBuyMinEquipment ? Force
        : FullBuy;

    public static string Label(string buyType) => buyType switch
    {
        Pistol => "Pistol",
        Eco => "Eco",
        SemiEco => "Semi-Eco",
        Force => "Force",
        FullBuy => "Full Buy",
        _ => buyType
    };

    /// <summary>
    /// Builds per-round team economy from freeze-end snapshots and round winners.
    /// Loss streak / bonus are tracked per starting side group (0 = first-snap T, 1 = CT) across the half swap.
    /// </summary>
    public static IReadOnlyList<TeamRoundEconomy> Build(
        IReadOnlyList<TeamEconomySnapshot> snapshots,
        IReadOnlyList<TeamRoundEnd> ends,
        IReadOnlyList<int>? pistolRounds = null)
    {
        pistolRounds ??= new[] { 1, 13 };
        var pistol = pistolRounds.ToHashSet();
        var ordered = snapshots.OrderBy(s => s.RoundIndex).ToList();
        if (ordered.Count == 0)
        {
            return Array.Empty<TeamRoundEconomy>();
        }

        // SteamId → group (0 = started as T, 1 = started as CT), same as scoreboard.
        var group = new Dictionary<ulong, int>();
        var sideOfGroup0 = new Dictionary<int, string>();
        foreach (var snap in ordered)
        {
            var entries = snap.Players.Where(p => p.Team is "Terrorist" or "CounterTerrorist").ToList();
            if (group.Count == 0)
            {
                foreach (var e in entries)
                {
                    group[e.SteamId] = e.Team == "Terrorist" ? 0 : 1;
                }
            }

            var votes = entries.Where(x => group.TryGetValue(x.SteamId, out var g) && g == 0)
                .GroupBy(x => x.Team!).OrderByDescending(g => g.Count()).FirstOrDefault();
            if (votes is not null)
            {
                sideOfGroup0[snap.RoundIndex] = votes.Key;
            }

            foreach (var e in entries.Where(x => !group.ContainsKey(x.SteamId)))
            {
                group[e.SteamId] = sideOfGroup0.TryGetValue(snap.RoundIndex, out var s0) && e.Team == s0 ? 0 : 1;
            }
        }

        var endByRound = ends.GroupBy(e => e.RoundIndex).ToDictionary(g => g.Key, g => g.First());
        var streak = new[] { 0, 0 };
        var list = new List<TeamRoundEconomy>();

        foreach (var snap in ordered)
        {
            var r = snap.RoundIndex;
            var isPistol = pistol.Contains(r);
            if (isPistol)
            {
                streak[0] = 0;
                streak[1] = 0;
            }

            var ct = snap.Players.Where(p => p.Team == "CounterTerrorist").ToList();
            var t = snap.Players.Where(p => p.Team == "Terrorist").ToList();
            var ctMeanEq = Mean(ct.Select(p => p.EquipmentValue));
            var tMeanEq = Mean(t.Select(p => p.EquipmentValue));
            var ctMeanMoney = Mean(ct.Select(p => p.Money));
            var tMeanMoney = Mean(t.Select(p => p.Money));

            // Which group is CT / T this round?
            var ctGroup = sideOfGroup0.TryGetValue(r, out var s0) && s0 == "CounterTerrorist" ? 0 : 1;
            var tGroup = 1 - ctGroup;
            // Prefer live team assignment from entries when groups known.
            if (ct.Count > 0 && group.TryGetValue(ct[0].SteamId, out var cg))
            {
                ctGroup = cg;
                tGroup = 1 - cg;
            }

            var ctBuy = ClassifyTeamBuy(ctMeanEq, isPistol);
            var tBuy = ClassifyTeamBuy(tMeanEq, isPistol);

            list.Add(new TeamRoundEconomy(
                r,
                isPistol,
                ctBuy,
                tBuy,
                Math.Round(ctMeanEq, 0),
                Math.Round(tMeanEq, 0),
                (int)Math.Round(ctMeanMoney),
                (int)Math.Round(tMeanMoney),
                streak[ctGroup],
                streak[tGroup],
                LossBonusAfterLosses(streak[ctGroup]),
                LossBonusAfterLosses(streak[tGroup]),
                endByRound.TryGetValue(r, out var end) ? end.Winner : null));

            if (endByRound.TryGetValue(r, out var outcome) && outcome.Winner is "Terrorist" or "CounterTerrorist")
            {
                var winnerGroup = outcome.Winner == "CounterTerrorist" ? ctGroup : tGroup;
                var loserGroup = 1 - winnerGroup;
                streak[winnerGroup] = 0;
                streak[loserGroup]++;
            }
        }

        return list;
    }

    private static double Mean(IEnumerable<int> values)
    {
        var list = values.ToList();
        return list.Count == 0 ? 0 : list.Average();
    }
}

public sealed record TeamEconomyPlayer(ulong SteamId, string Team, int Money, int EquipmentValue);

public sealed record TeamEconomySnapshot(int RoundIndex, IReadOnlyList<TeamEconomyPlayer> Players);

public sealed record TeamRoundEnd(int RoundIndex, string? Winner);

public sealed record TeamRoundEconomy(
    int Round,
    bool IsPistol,
    string CtBuyType,
    string TBuyType,
    double CtMeanEquipment,
    double TMeanEquipment,
    int CtMeanMoney,
    int TMeanMoney,
    int CtLossStreak,
    int TLossStreak,
    int CtLossBonus,
    int TLossBonus,
    string? Winner);
