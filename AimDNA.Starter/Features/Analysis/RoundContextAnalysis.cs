namespace AimDNA.Starter;

/// <summary>Situations of the local player in one live round.</summary>
/// <param name="Entry">T side and the local player took part in the opening duel (first kill of the round).</param>
/// <param name="Retake">CT side, the bomb was planted and the local player was alive at the plant.</param>
/// <param name="PostPlant">T side, the bomb was planted and the local player was alive at the plant.</param>
/// <param name="ClutchVs">1vN: enemies alive when the local player became the last living teammate; null = no clutch.</param>
internal sealed record RoundContextRow(
    int RoundIndex,
    string? Side,
    string? BuyType,
    bool ForceBuy,
    bool Entry,
    bool Retake,
    bool PostPlant,
    int? ClutchVs,
    bool? Won,
    int Kills,
    int Deaths,
    int HeadshotKills,
    int Damage,
    int Shots,
    int Hits,
    double? MedianPlacementDeg,
    IReadOnlyList<string> Contexts);

internal sealed record ContextStats(
    string Key,
    string Label,
    int Rounds,
    int RoundsWithOutcome,
    int Wins,
    double? WinRate,
    int Kills,
    int Deaths,
    double KillsPerRound,
    double? Adr,
    double? SurvivalRate,
    double? Accuracy,
    double? HeadshotKillShare,
    double? MedianPlacementDeg);

internal sealed record RoundContextAnalysis(
    int Rounds,
    IReadOnlyList<ContextStats> Contexts,
    IReadOnlyList<RoundContextRow> RoundList,
    IReadOnlyList<AnalysisInsight> Insights,
    string Note);

/// <summary>
/// Backlog 5: results split by situation — side, entry, post-plant, retake, clutch (1v1 … 1v5) and the round's buy
/// (pistol / eco / semi-eco / force / semi-buy / full buy from <see cref="EconomyCalculator"/>). Demo-only (no sync needed);
/// the crosshair placement column uses FOV openings when available.
/// </summary>
internal static class RoundContextAnalyzer
{
    private const string Terrorist = "Terrorist";
    private const string CounterTerrorist = "CounterTerrorist";

    /// <summary>Stable order and Polish labels of the context keys.</summary>
    public static readonly IReadOnlyList<(string Key, string Label)> Keys = new[]
    {
        ("all", "Wszystkie rundy"),
        ("t", "Strona T"),
        ("ct", "Strona CT"),
        ("entry", "Wejście (opening duel na T)"),
        ("post_plant", "Po podłożeniu bomby (T)"),
        ("retake", "Retake (CT po podłożeniu)"),
        ("clutch", "Clutch (ostatni żywy)"),
        ("clutch_1v1", "Clutch 1v1"),
        ("clutch_1vx", "Clutch 1v2+"),
        ("pistol", "Runda pistoletowa"),
        ("eco", "Eco"),
        ("semi_eco", "Semi-eco"),
        ("force", "Force buy"),
        ("semi_buy", "Semi-buy"),
        ("full_buy", "Full buy")
    };

    public static RoundContextAnalysis? Compute(
        MatchInputs inputs,
        EconomyFeatures? economy,
        IReadOnlyList<FovOnset>? openings,
        AnalysisConfig config)
    {
        var rounds = RoundTimeline.Build(inputs);
        if (rounds.Count == 0)
        {
            return null;
        }

        var demo = inputs.Demo;
        var combat = (demo.CombatEvents ?? Array.Empty<Cs2CombatEvent>()).Where(e => e.Tick.HasValue).OrderBy(e => e.Tick).ToList();
        var fires = (demo.WeaponFireEvents ?? Array.Empty<Cs2WeaponFireEvent>())
            .Where(e => e.Tick.HasValue && inputs.Local.Matches(e.UserId, e.SteamId) && WeaponClassifier.IsClickFiredGun(e.Weapon))
            .ToList();
        var plants = (demo.ObjectiveEvents ?? Array.Empty<Cs2ObjectiveEvent>())
            .Where(o => o.EventType == "bomb_planted" && o.Tick.HasValue)
            .Select(o => o.Tick!.Value)
            .OrderBy(t => t)
            .ToList();
        var roundEnds = demo.RoundEndEvents ?? Array.Empty<Cs2RoundEndEvent>();
        var economyByRound = (economy?.RoundList ?? Array.Empty<RoundEconomy>()).ToDictionary(r => r.RoundIndex);
        var localId = inputs.Local.UserId;

        var rows = new List<RoundContextRow>();
        foreach (var r in rounds)
        {
            var from = r.FreezeEndTick ?? r.StartTick;
            var to = r.EndTick ?? r.NextStartTick - 1;
            var rosterTick = r.FreezeEndTick ?? r.StartTick;

            // Teams from the first frame of each player at or after the roster tick (living players only).
            var teamOf = new Dictionary<int, string>();
            foreach (var (uid, frames) in inputs.FramesByUserId)
            {
                var f = frames.FirstOrDefault(x => x.Tick >= rosterTick && x.Tick < r.NextStartTick);
                if (f?.TeamSide is Terrorist or CounterTerrorist && f.IsAlive != false)
                {
                    teamOf[uid] = f.TeamSide;
                }
            }

            var localFrame = inputs.LocalFrames.FirstOrDefault(x => x.Tick >= rosterTick && x.Tick < r.NextStartTick);
            var localTeam = localFrame?.TeamSide is Terrorist or CounterTerrorist ? localFrame.TeamSide
                : localId is int lid && teamOf.TryGetValue(lid, out var lt) ? lt : null;
            if (localId is int l && localTeam is not null)
            {
                teamOf[l] = localTeam;
            }

            bool IsLocal(int? uid, ulong? sid) => inputs.Local.Matches(uid, sid);
            bool IsEnemy(int? uid) => uid is int u && teamOf.TryGetValue(u, out var t) && localTeam is not null && t != localTeam;

            var inRound = combat.Where(e => e.Tick >= from && e.Tick <= to).ToList();
            var deaths = inRound.Where(e => e.EventType == "player_death").ToList();
            var localKills = deaths.Where(d => IsLocal(d.AttackerUserId, d.AttackerSteamId) && !IsLocal(d.VictimUserId, d.VictimSteamId) &&
                                               (localTeam is null || IsEnemy(d.VictimUserId))).ToList();
            var localDeath = deaths.FirstOrDefault(d => IsLocal(d.VictimUserId, d.VictimSteamId));
            var damage = inRound
                .Where(e => e.EventType == "player_hurt" && IsLocal(e.AttackerUserId, e.AttackerSteamId) &&
                            !IsLocal(e.VictimUserId, e.VictimSteamId) && (localTeam is null || IsEnemy(e.VictimUserId)))
                .ToList();
            var gunHits = damage.Count(e => WeaponClassifier.IsClickFiredGun(e.Weapon));

            // Opening duel: first kill between opposing players.
            var first = deaths.FirstOrDefault(d => d.AttackerUserId is int a && d.VictimUserId is int v && a != v &&
                                                   teamOf.TryGetValue(a, out var ta) && teamOf.TryGetValue(v, out var tv) && ta != tv);
            var inOpening = first is not null &&
                            (IsLocal(first.AttackerUserId, first.AttackerSteamId) || IsLocal(first.VictimUserId, first.VictimSteamId));

            int? plantTick = plants.Where(t => t >= from && t <= to).Select(t => (int?)t).FirstOrDefault();
            var aliveAtPlant = plantTick is int pt && (localDeath is null || localDeath.Tick > pt);

            // Clutch: replay deaths; the moment the local player is the last living teammate vs ≥ 1 enemy.
            int? clutchVs = null;
            if (localTeam is not null && localId is int me)
            {
                var alive = new Dictionary<int, string>(teamOf);
                foreach (var d in deaths)
                {
                    if (d.VictimUserId is int v)
                    {
                        alive.Remove(v);
                    }

                    if (!alive.ContainsKey(me))
                    {
                        break;
                    }

                    var mates = alive.Count(kv => kv.Value == localTeam);
                    var enemies = alive.Count(kv => kv.Value != localTeam);
                    if (mates == 1 && enemies > 0)
                    {
                        clutchVs = enemies;
                        break;
                    }
                }
            }

            var end = r.EndTick is int et ? roundEnds.FirstOrDefault(x => x.Tick == et) : null;
            bool? won = end?.Winner is null || localTeam is null ? null : end.Winner == localTeam;
            economyByRound.TryGetValue(r.RoundIndex, out var eco);
            var side = localTeam == Terrorist ? "T" : localTeam == CounterTerrorist ? "CT" : null;
            var placement = openings?
                .Where(o => o.RoundIndex == r.RoundIndex)
                .Select(o => o.AngleOffAxisDeg)
                .ToList();

            var row = new RoundContextRow(
                r.RoundIndex,
                side,
                eco?.BuyType,
                eco?.ForceBuy == true,
                side == "T" && inOpening,
                side == "CT" && aliveAtPlant,
                side == "T" && aliveAtPlant,
                clutchVs,
                won,
                localKills.Count,
                localDeath is null ? 0 : 1,
                localKills.Count(k => k.HitGroup == SprayAnalyzer.HeadHitGroup),
                damage.Sum(e => e.Damage ?? 0),
                fires.Count(f => f.Tick >= from && f.Tick <= to),
                gunHits,
                placement is { Count: > 0 } ? AnalysisMath.R(AnalysisMath.Median(placement), 3) : null,
                Array.Empty<string>());
            rows.Add(row with { Contexts = ContextsOf(row) });
        }

        var stats = Keys
            .Select(k => Stats(k.Key, k.Label, rows.Where(x => x.Contexts.Contains(k.Key)).ToList()))
            .Where(s => s.Rounds > 0)
            .ToList();
        return new RoundContextAnalysis(
            rows.Count,
            stats,
            rows,
            Insights(stats, config),
            "Live rounds from RoundTimeline; teams from each player's first frame after freeze end. Entry = T side and involved in the " +
            "first kill of the round (ZAŁOŻENIE: bez stref bombsite'ów w demie wejście = opening duel na T). Retake / post-plant = alive at " +
            "bomb_planted. Clutch = local player last living teammate vs ≥ 1 enemy (stats cover the whole round). Buy type from " +
            "EconomyFeatures (force = force buy flag, otherwise its buy class). ADR = damage to enemies / rounds (not capped at 100 per victim).");
    }

    internal static IReadOnlyList<string> ContextsOf(RoundContextRow r)
    {
        var list = new List<string> { "all" };
        if (r.Side == "T")
        {
            list.Add("t");
        }
        else if (r.Side == "CT")
        {
            list.Add("ct");
        }

        if (r.Entry)
        {
            list.Add("entry");
        }

        if (r.PostPlant)
        {
            list.Add("post_plant");
        }

        if (r.Retake)
        {
            list.Add("retake");
        }

        if (r.ClutchVs is int vs)
        {
            list.Add("clutch");
            list.Add(vs == 1 ? "clutch_1v1" : "clutch_1vx");
        }

        if (r.ForceBuy)
        {
            list.Add("force");
        }
        else if (r.BuyType is { } b)
        {
            list.Add(b);
        }

        return list;
    }

    internal static ContextStats Stats(string key, string label, IReadOnlyList<RoundContextRow> rows)
    {
        var withOutcome = rows.Where(x => x.Won.HasValue).ToList();
        var wins = withOutcome.Count(x => x.Won == true);
        var kills = rows.Sum(x => x.Kills);
        var shots = rows.Sum(x => x.Shots);
        var placement = rows.Where(x => x.MedianPlacementDeg.HasValue).Select(x => x.MedianPlacementDeg!.Value).ToList();
        return new ContextStats(
            key,
            label,
            rows.Count,
            withOutcome.Count,
            wins,
            AnalysisMath.Share(wins, withOutcome.Count),
            kills,
            rows.Sum(x => x.Deaths),
            rows.Count == 0 ? 0 : Math.Round(kills / (double)rows.Count, 3),
            rows.Count == 0 ? null : Math.Round(rows.Sum(x => x.Damage) / (double)rows.Count, 1),
            AnalysisMath.Share(rows.Count(x => x.Deaths == 0), rows.Count),
            shots < 10 ? null : AnalysisMath.Share(rows.Sum(x => x.Hits), shots),
            kills == 0 ? null : AnalysisMath.Share(rows.Sum(x => x.HeadshotKills), kills),
            AnalysisMath.R(AnalysisMath.Median(placement), 3));
    }

    private static IReadOnlyList<AnalysisInsight> Insights(IReadOnlyList<ContextStats> stats, AnalysisConfig config)
    {
        var list = new List<AnalysisInsight>();
        var all = stats.FirstOrDefault(s => s.Key == "all");
        if (all?.Adr is not double baseAdr || all.Rounds < 2 * config.ContextMinRoundsForInsight)
        {
            return list;
        }

        foreach (var s in stats.Where(s => s.Key != "all" && s.Rounds >= config.ContextMinRoundsForInsight))
        {
            if (s.Key is "t" or "ct")
            {
                continue;
            }

            if (s.Adr is double adr && adr < 0.6 * baseAdr && baseAdr >= 40)
            {
                list.Add(new AnalysisInsight($"context-weak-{s.Key}", "Kontekst rundy",
                    $"Słabszy wpływ: {s.Label.ToLowerInvariant()}",
                    $"ADR w tej sytuacji {adr:0} vs {baseAdr:0} ogółem ({s.Rounds} rund, wygrane {AnalysisMath.Pct(s.WinRate)}). " +
                    ContextTip(s.Key),
                    "warning"));
            }
            else if (s.Adr is double hi && hi > 1.4 * baseAdr && s.WinRate is >= 0.5)
            {
                list.Add(new AnalysisInsight($"context-strong-{s.Key}", "Kontekst rundy",
                    $"Mocna strona: {s.Label.ToLowerInvariant()}",
                    $"ADR {hi:0} vs {baseAdr:0} ogółem, wygrane {AnalysisMath.Pct(s.WinRate)} ({s.Rounds} rund)."));
            }
        }

        if (stats.FirstOrDefault(s => s.Key == "clutch") is { Rounds: >= 3 } clutch && clutch.WinRate is < 0.2)
        {
            list.Add(new AnalysisInsight("context-clutch", "Kontekst rundy",
                "Przegrane clutche",
                $"Wygrane clutche: {clutch.Wins}/{clutch.RoundsWithOutcome}. W 1vX graj na czas i informację (dźwięk, bomba) zamiast szukać pojedynków.",
                "warning"));
        }

        return list;
    }

    private static string ContextTip(string key) => key switch
    {
        "entry" => "Wchodź z flashem od kolegi i pre-aimem pierwszego kąta; nie peekuj solo bez utility.",
        "retake" => "Na retake czekaj na kolegów i używaj granatów na plant; nie wchodź pojedynczo.",
        "post_plant" => "Po plancie graj z kąta na bombę zamiast szukać fragów.",
        "eco" or "semi_eco" => "Na eco grajcie razem na bliskich kątach, żeby zabrać broń przeciwnikowi.",
        "force" => "Force buy działa, gdy cała drużyna kupuje — uzgadniaj ekonomię.",
        "full_buy" => "Na full buy masz najlepszy sprzęt — tu każdy pojedynek się liczy; ćwicz aim i placement.",
        "pistol" => "Na pistoletówkach celuj w głowę i strzelaj tapami, bez sprayu.",
        _ => "Przejrzyj te rundy w powtórce."
    };
}
