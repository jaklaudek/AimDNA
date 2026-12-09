namespace AimDNA.Starter;

internal sealed record RoundEconomy(
    int RoundIndex,
    int StartTick,
    int? FreezeEndTick,
    string? Team,
    int? StartMoney,
    int? MoneyAfterBuy,
    int? Spent,
    int? EquipmentValue,
    double? TeamMeanEquipmentValue,
    int TeammatesCounted,
    double? EquipmentVsTeam,
    string? BuyType,
    string? TeamBuyType,
    bool? AlignedWithTeam,
    bool ForceBuy,
    bool Save,
    string? Outcome);

internal sealed record EconomyFeatures(
    int Rounds,
    int RoundsWithEconomy,
    IReadOnlyDictionary<string, int> BuyTypeCounts,
    int ForceBuys,
    int Saves,
    int RoundsComparedWithTeam,
    int MisalignedWithTeam,
    double? MeanSpent,
    double? MeanEquipmentValue,
    double? MeanEquipmentVsTeam,
    int RoundsWon,
    IReadOnlyList<RoundEconomy> RoundList,
    string Note);

/// <summary>
/// B5 economy (demo only). Money and equipment value come from the per-frame player state (<c>m_iAccount</c>,
/// current equipment value): start money at the round start, money and equipment after buying at freeze-time end.
/// The parser's freeze-end snapshot is used only for its tick, because its equipment value is stale for the
/// recording player and 0 for bots.
/// </summary>
internal static class EconomyCalculator
{
    public const string Pistol = "pistol";
    public const string Eco = "eco";
    public const string SemiEco = "semi_eco";
    public const string SemiBuy = "semi_buy";
    public const string FullBuy = "full_buy";

    /// <summary>A frame within this many ticks after the round start / freeze end stands for that moment.</summary>
    public const int FrameSearchTicks = 64;

    public static EconomyFeatures Compute(MatchInputs inputs, EconomyConfig config)
    {
        var rounds = RoundTimeline.Build(inputs);
        var roundEnds = inputs.Demo.RoundEndEvents ?? Array.Empty<Cs2RoundEndEvent>();
        var localId = inputs.Local.UserId;
        var list = new List<RoundEconomy>();
        var pistolRounds = config.PistolRoundsFor(inputs.Demo.GameModeLabel);
        foreach (var r in rounds)
        {
            var pistol = pistolRounds.Contains(r.RoundIndex);
            var startFrame = FrameAtOrAfter(inputs.LocalFrames, r.StartTick, Math.Min(r.NextStartTick, r.StartTick + FrameSearchTicks));
            var buyFrame = r.FreezeEndTick is int fe
                ? FrameAtOrAfter(inputs.LocalFrames, fe, Math.Min(r.NextStartTick, fe + FrameSearchTicks))
                : null;
            var team = buyFrame?.TeamSide ?? startFrame?.TeamSide;
            var startMoney = startFrame?.Money;
            var afterBuy = buyFrame?.Money;
            int? spent = startMoney is int sm && afterBuy is int ab ? Math.Max(0, sm - ab) : null;
            var equipment = buyFrame?.EquipmentValue;

            var mates = new List<int>();
            if (r.FreezeEndTick is int freezeEnd && team is not null)
            {
                foreach (var (uid, frames) in inputs.FramesByUserId.OrderBy(kv => kv.Key))
                {
                    if (uid == localId)
                    {
                        continue;
                    }

                    var f = FrameAtOrAfter(frames, freezeEnd, Math.Min(r.NextStartTick, freezeEnd + FrameSearchTicks));
                    if (f is { EquipmentValue: int eq } && f.TeamSide == team && f.IsAlive != false)
                    {
                        mates.Add(eq);
                    }
                }
            }

            double? teamMean = mates.Count == 0 ? null : Math.Round(mates.Average(), 1);
            var buyType = equipment is int e ? Classify(e, pistol, config) : null;
            var teamBuyType = teamMean is double tm ? Classify(tm, pistol, config) : null;
            bool? aligned = pistol || equipment is null || teamMean is null
                ? null
                : equipment.Value >= config.SemiEcoMaxEquipment == teamMean.Value >= config.SemiEcoMaxEquipment;
            // A round that ends with full-buy equipment (e.g. weapons kept from the last round) is not a force buy.
            var force = !pistol && startMoney is int money && spent is int s && money < config.FullBuyMoney &&
                        s >= Math.Max(config.ForceMinSpend, config.ForceSpendShare * money) &&
                        !(equipment is int fullEq && fullEq >= config.FullBuyMinEquipment);
            // Armour-only rounds (kevlar + helmet = 1000) are saves, hence "≤" the armour price.
            var save = !pistol && spent is int sp && equipment is int eqv && sp <= config.SaveMaxSpend &&
                       eqv < config.SemiEcoMaxEquipment;
            var end = r.EndTick is int et ? roundEnds.FirstOrDefault(x => x.Tick == et) : null;
            string? outcome = end?.Winner is null || team is null ? null : end.Winner == team ? "won" : "lost";

            list.Add(new RoundEconomy(
                r.RoundIndex,
                r.StartTick,
                r.FreezeEndTick,
                team,
                startMoney,
                afterBuy,
                spent,
                equipment,
                teamMean,
                mates.Count,
                equipment is int ev && teamMean is double tmv ? Math.Round(ev - tmv, 1) : null,
                buyType,
                teamBuyType,
                aligned,
                force,
                save,
                outcome));
        }

        var withEq = list.Where(x => x.EquipmentValue.HasValue).ToList();
        var compared = list.Where(x => x.AlignedWithTeam.HasValue).ToList();
        var spentList = list.Where(x => x.Spent.HasValue).Select(x => (double)x.Spent!.Value).ToList();
        var vsTeam = list.Where(x => x.EquipmentVsTeam.HasValue).Select(x => x.EquipmentVsTeam!.Value).ToList();
        return new EconomyFeatures(
            list.Count,
            withEq.Count,
            new[] { Pistol, Eco, SemiEco, SemiBuy, FullBuy }.ToDictionary(k => k, k => list.Count(x => x.BuyType == k)),
            list.Count(x => x.ForceBuy),
            list.Count(x => x.Save),
            compared.Count,
            compared.Count(x => x.AlignedWithTeam == false),
            spentList.Count == 0 ? null : Math.Round(spentList.Average(), 1),
            withEq.Count == 0 ? null : Math.Round(withEq.Average(x => x.EquipmentValue!.Value), 1),
            vsTeam.Count == 0 ? null : Math.Round(vsTeam.Average(), 1),
            list.Count(x => x.Outcome == "won"),
            list,
            "Equipment value at freeze-time end (purchases later in buy time are missed); team mean over living teammates " +
            "(bots included). Buy classes by the player's own equipment value; pistol rounds are not classified as force/save.");
    }

    internal static string Classify(double equipment, bool pistol, EconomyConfig config) =>
        pistol ? Pistol
        : equipment < config.EcoMaxEquipment ? Eco
        : equipment < config.SemiEcoMaxEquipment ? SemiEco
        : equipment < config.FullBuyMinEquipment ? SemiBuy
        : FullBuy;

    private static Cs2PlayerStateSample? FrameAtOrAfter(IReadOnlyList<Cs2PlayerStateSample> frames, int fromTick, int toTickExclusive)
    {
        foreach (var f in frames)
        {
            var t = f.Tick ?? int.MinValue;
            if (t >= toTickExclusive)
            {
                break;
            }

            if (t >= fromTick && f.Money.HasValue)
            {
                return f;
            }
        }

        return null;
    }
}
