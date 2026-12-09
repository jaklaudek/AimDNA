using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AimDNA.Ingest;

/// <summary>Match-level facts derived from the slim demo document (scoreboard, rounds, kills, score).</summary>
public sealed class MatchAnalysis
{
    public string MapName { get; set; } = "";
    public string? Mode { get; set; }
    public double? PlaybackSeconds { get; set; }
    public string? LocalSideStart { get; set; }
    public int? ScoreLocal { get; set; }
    public int? ScoreEnemy { get; set; }
    public string? Result { get; set; }
    public string? LocalName { get; set; }
    public List<MatchPlayerRow> Players { get; } = new();
    public List<MatchRoundRow> Rounds { get; } = new();
    public List<MatchEventRow> Events { get; } = new();
}

public static class MatchAnalyzer
{
    private const string Terrorist = "Terrorist";
    private const string CounterTerrorist = "CounterTerrorist";

    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    public static MatchAnalysis Analyze(string slimJson, ulong? localSteamId)
    {
        var doc = JsonSerializer.Deserialize<Slim>(slimJson, Options) ?? new Slim();
        var players = doc.Players ?? new List<SlimPlayer>();
        var rosterPlayingCount = players.Count(p =>
            !p.IsBot &&
            p.SteamId is > 0 &&
            (p.Team is Terrorist or CounterTerrorist));

        var result = new MatchAnalysis
        {
            MapName = doc.MapName ?? "unknown",
            PlaybackSeconds = doc.PlaybackTimeSeconds,
            Mode = ResolveMode(doc.GameModeLabel, doc.GameType, doc.GameMode, rosterPlayingCount)
        };

        var combat = doc.CombatEvents ?? new List<SlimCombat>();
        var deaths = combat.Where(e => e.EventType == "player_death").ToList();
        var profiles = (doc.BehavioralProfiles ?? new List<SlimProfile>())
            .GroupBy(p => p.PlayerName).ToDictionary(g => g.Key, g => g.First());

        foreach (var p in players.Where(p => p.SteamId is > 0 && !p.IsBot))
        {
            var steam = p.SteamId!.Value;
            profiles.TryGetValue(p.Name ?? "", out var prof);
            result.Players.Add(new MatchPlayerRow
            {
                SteamId = steam.ToString(CultureInfo.InvariantCulture),
                Name = p.Name,
                Team = p.Team,
                IsLocal = localSteamId == steam,
                Kills = prof?.Kills,
                Deaths = prof?.Deaths,
                Assists = deaths.Count(e => e.AssisterSteamId == steam),
                Adr = prof?.Adr,
                HsPercent = prof?.HeadshotPercent
            });
        }

        result.LocalName = result.Players.FirstOrDefault(p => p.IsLocal)?.Name;

        var snapshots = (doc.EconomySnapshots ?? new List<SlimSnapshot>()).OrderBy(s => s.RoundIndex).ToList();
        var starts = doc.RoundStartTicks ?? new List<int>();
        if (localSteamId is { } local)
        {
            result.LocalSideStart = snapshots
                .Select(s => s.PlayerEconomy?.FirstOrDefault(e => e.SteamId == local)?.Team)
                .FirstOrDefault(t => t is Terrorist or CounterTerrorist);
        }

        var scoreLocal = 0;
        var scoreEnemy = 0;
        var rounds = (doc.RoundEndEvents ?? new List<SlimRoundEnd>()).OrderBy(r => r.RoundIndex).ToList();
        foreach (var end in rounds)
        {
            var snap = snapshots.FirstOrDefault(s => s.RoundIndex == end.RoundIndex);
            var localSide = localSteamId is { } l ? snap?.PlayerEconomy?.FirstOrDefault(e => e.SteamId == l)?.Team : null;
            result.Rounds.Add(new MatchRoundRow
            {
                RoundNo = end.RoundIndex,
                WinnerSide = end.Winner,
                LocalSide = localSide,
                StartTick = snap?.Tick ?? (end.RoundIndex >= 1 && end.RoundIndex <= starts.Count ? starts[end.RoundIndex - 1] : null),
                EndTick = end.Tick
            });

            if (localSide is Terrorist or CounterTerrorist && end.Winner is Terrorist or CounterTerrorist)
            {
                if (end.Winner == localSide)
                {
                    scoreLocal++;
                }
                else
                {
                    scoreEnemy++;
                }
            }
        }

        if (result.Rounds.Any(r => r.LocalSide is not null))
        {
            result.ScoreLocal = scoreLocal;
            result.ScoreEnemy = scoreEnemy;
            result.Result = scoreLocal > scoreEnemy ? "win" : scoreLocal < scoreEnemy ? "loss" : "draw";
        }

        int? RoundOf(int tick) => result.Rounds
            .Where(r => r.StartTick is { } s && r.EndTick is { } e && tick >= s && tick <= e)
            .Select(r => (int?)r.RoundNo).FirstOrDefault();

        foreach (var death in deaths)
        {
            result.Events.Add(new MatchEventRow
            {
                RoundNo = RoundOf(death.Tick),
                Tick = death.Tick,
                Kind = "kill",
                ActorSteamId = death.AttackerSteamId?.ToString(CultureInfo.InvariantCulture),
                TargetSteamId = death.VictimSteamId?.ToString(CultureInfo.InvariantCulture),
                Weapon = death.Weapon,
                Headshot = death.IsHeadshot
            });
        }

        foreach (var objective in doc.ObjectiveEvents ?? new List<SlimObjective>())
        {
            if (objective.EventType is not ("bomb_planted" or "bomb_defused" or "bomb_exploded"))
            {
                continue;
            }

            result.Events.Add(new MatchEventRow
            {
                RoundNo = RoundOf(objective.Tick),
                Tick = objective.Tick,
                Kind = objective.EventType,
                ActorSteamId = objective.PlayerSteamId?.ToString(CultureInfo.InvariantCulture),
                PayloadJson = objective.Site is null ? null : new JsonObject { ["site"] = objective.Site }.ToJsonString()
            });
        }

        return result;
    }

    private static string? ResolveMode(string? label, int? gameType, int? gameMode, int rosterPlayingCount)
    {
        if (!string.IsNullOrWhiteSpace(label))
        {
            var normalized = label.Trim().ToLowerInvariant();
            // Older go-parser builds used end-of-demo Playing() and could stamp "wingman"
            // onto a full 5v5 roster after everyone moved to spectator/unassigned.
            if (GameModeLabels.IsWingman(normalized) && rosterPlayingCount >= 8)
            {
                return GameModeLabels.Competitive;
            }

            return normalized;
        }

        if (gameType is null && gameMode is null)
        {
            return rosterPlayingCount > 0
                ? GameModeLabels.FromValve(null, null, rosterPlayingCount)
                : null;
        }

        return GameModeLabels.FromValve(gameType, gameMode, rosterPlayingCount);
    }

    private sealed class Slim
    {
        public string? MapName { get; set; }
        public double? PlaybackTimeSeconds { get; set; }
        public int? GameType { get; set; }
        public int? GameMode { get; set; }
        public string? GameModeLabel { get; set; }
        public List<int>? RoundStartTicks { get; set; }
        public List<SlimProfile>? BehavioralProfiles { get; set; }
        public List<SlimPlayer>? Players { get; set; }
        public List<SlimCombat>? CombatEvents { get; set; }
        public List<SlimObjective>? ObjectiveEvents { get; set; }
        public List<SlimSnapshot>? EconomySnapshots { get; set; }
        public List<SlimRoundEnd>? RoundEndEvents { get; set; }
    }

    private sealed class SlimPlayer
    {
        public string? Name { get; set; }
        public ulong? SteamId { get; set; }
        public string? Team { get; set; }
        public bool IsBot { get; set; }
    }

    private sealed class SlimProfile
    {
        public string PlayerName { get; set; } = "";
        public int Kills { get; set; }
        public int Deaths { get; set; }
        public double Adr { get; set; }
        public double HeadshotPercent { get; set; }
    }

    private sealed class SlimCombat
    {
        public string EventType { get; set; } = "";
        public int Tick { get; set; }
        public ulong? AttackerSteamId { get; set; }
        public ulong? VictimSteamId { get; set; }
        public ulong? AssisterSteamId { get; set; }
        public string? Weapon { get; set; }
        public bool? IsHeadshot { get; set; }
    }

    private sealed class SlimObjective
    {
        public string EventType { get; set; } = "";
        public int Tick { get; set; }
        public ulong? PlayerSteamId { get; set; }
        public string? Site { get; set; }
    }

    private sealed class SlimSnapshot
    {
        public int Tick { get; set; }
        public int RoundIndex { get; set; }
        public List<SlimEconomy>? PlayerEconomy { get; set; }
    }

    private sealed class SlimEconomy
    {
        public ulong SteamId { get; set; }
        public string? Team { get; set; }
    }

    private sealed class SlimRoundEnd
    {
        public int Tick { get; set; }
        public int RoundIndex { get; set; }
        public string? Winner { get; set; }
    }
}
