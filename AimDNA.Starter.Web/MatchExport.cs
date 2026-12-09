using System.Globalization;
using System.IO.Compression;
using System.Text;
using AimDNA.Ingest;

namespace AimDNA.Starter.Web;

/// <summary>
/// Full CSV export of one match: every table the dashboard shows, plus raw per-event rows
/// (kills, shots, reaction-time samples). CSV is RFC 4180: comma separator, dot decimals
/// (invariant culture), UTF-8 with BOM so Excel and pandas both read Polish names correctly.
/// </summary>
internal sealed class MatchExportService
{
    public static readonly IReadOnlyList<(string Name, string Description)> Tables = new[]
    {
        ("summary", "Podsumowanie meczu, synchronizacja, profil i walka (klucz → wartość)"),
        ("rounds", "Rundy: wynik, strona, czas, K/D/A, obrażenia, strzały, ekonomia drużyn"),
        ("scoreboard", "Tabela wyników wszystkich graczy"),
        ("profile", "Składowe profilu 5 wymiarów (wartość surowa, wynik 0–100, waga, wkład)"),
        ("kills", "Wszystkie zabójstwa w meczu z pozycjami i flagami"),
        ("shots", "Strzały analizowanego gracza z pozycjami"),
        ("reaction", "Próbki czasu reakcji"),
        ("timeline", "Zdarzenia osi czasu rund analizowanego gracza"),
        ("sync", "Bramki jakości synchronizacji")
    };

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private readonly FeaturesCatalogService _catalog;
    private readonly FeatureDashboardService _dashboard;
    private readonly MatchEventsService _events;

    public MatchExportService(FeaturesCatalogService catalog, FeatureDashboardService dashboard, MatchEventsService events)
    {
        _catalog = catalog;
        _dashboard = dashboard;
        _events = events;
    }

    public static bool IsTable(string name) => Tables.Any(t => t.Name == name);

    /// <summary>File name stem like <c>aimdna_de_mirage_2026-12-03_1234</c>.</summary>
    public string FileStem(string sessionId)
    {
        var s = _catalog.GetSummaries().FirstOrDefault(x => x.Id == sessionId);
        var map = Safe(s?.MapName ?? "mecz");
        var date = s?.EndedUtc?.ToLocalTime().ToString("yyyy-MM-dd", Inv) ?? "";
        return string.Join('_', new[] { "aimdna", map, date, Safe(sessionId) }.Where(x => x.Length > 0));
    }

    public string? Table(string sessionId, string table)
    {
        if (_catalog.GetBundle(sessionId) is not { } bundle)
        {
            return null;
        }

        var csv = new Csv();
        switch (table)
        {
            case "summary": Summary(csv, sessionId, bundle); break;
            case "rounds": Rounds(csv, sessionId); break;
            case "scoreboard": Scoreboard(csv, sessionId); break;
            case "profile": Profile(csv, sessionId); break;
            case "kills": Kills(csv, bundle); break;
            case "shots": Shots(csv, bundle); break;
            case "reaction": Reaction(csv, bundle); break;
            case "timeline": Timeline(csv, sessionId); break;
            case "sync": Sync(csv, sessionId); break;
            default: return null;
        }

        return csv.ToString();
    }

    /// <summary>ZIP with one CSV per table (all of <see cref="Tables"/>) and a README describing them.</summary>
    public byte[]? Zip(string sessionId)
    {
        if (_catalog.GetBundle(sessionId) is null)
        {
            return null;
        }

        var stem = FileStem(sessionId);
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var readme = new StringBuilder();
            readme.AppendLine($"{AppBranding.Name} — eksport meczu {sessionId}");
            readme.AppendLine($"Wygenerowano: {DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm", Inv)}");
            readme.AppendLine("Format: CSV (RFC 4180), separator przecinek, kropka dziesiętna, UTF-8 z BOM.");
            readme.AppendLine();
            foreach (var (name, description) in Tables)
            {
                var text = Table(sessionId, name) ?? "";
                var entry = zip.CreateEntry($"{stem}_{name}.csv", CompressionLevel.Optimal);
                using (var w = new StreamWriter(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)))
                {
                    w.Write(text);
                }

                readme.AppendLine($"{stem}_{name}.csv — {description}");
            }

            var r = zip.CreateEntry("README.txt");
            using var rw = new StreamWriter(r.Open(), new UTF8Encoding(true));
            rw.Write(readme.ToString());
        }

        return ms.ToArray();
    }

    private void Summary(Csv csv, string id, FeaturesCatalogService.FeatureBundle bundle)
    {
        csv.Row("section", "key", "value");
        var s = _catalog.GetSummaries().FirstOrDefault(x => x.Id == id);
        void M(string key, object? value) => csv.Row("match", key, value);
        M("id", id);
        M("map", s?.MapName ?? bundle.Features.MapName);
        M("mode", _dashboard.GetGameMode(id));
        M("ended_local", s?.EndedUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", Inv));
        M("player", s?.LocalPlayerName ?? bundle.Features.LocalPlayerName);
        M("steam_id", bundle.Features.LocalPlayerSteamId);
        M("result", s?.Result);
        M("score_local", s?.ScoreLocal);
        M("score_enemy", s?.ScoreEnemy);
        M("sync_status", s?.SyncStatus);
        M("sync_passed", s?.SyncPassed ?? bundle.Features.SyncPassed);
        M("excluded_from_rt", s?.ExcludedFromRt ?? bundle.Features.ExcludedFromRt);
        M("features_schema", bundle.Features.SchemaVersion);

        if (_dashboard.GetSyncReport(id) is { } sync)
        {
            void S(string key, object? value) => csv.Row("sync", key, value);
            S("matched_pairs", sync.MatchedPairCount);
            S("median_abs_residual_ms", sync.MedianAbsResidualMs);
            S("p95_abs_residual_ms", sync.P95AbsResidualMs);
            S("drift_ms_per_match", sync.DriftMsPerMatch);
            S("calibration_weapon", sync.CalibrationWeapon);
            S("offset_refinement_ms", sync.OffsetRefinementMs);
            S("failure_reason", sync.FailureReason);
        }

        if (_dashboard.GetProfileRadar(id) is { } radar)
        {
            csv.Row("profile", "overall", radar.Overall);
            csv.Row("profile", "tilt_meter", radar.TiltMeter);
            csv.Row("profile", "archetype", radar.Archetype);
            foreach (var axis in radar.Axes)
            {
                csv.Row("profile", "dimension:" + axis.Label, axis.Value);
            }
        }

        if (_dashboard.GetCombatSummary(id) is { } c)
        {
            void C(string key, object? value) => csv.Row("combat", key, value);
            C("shots", c.Shots);
            C("hits", c.Hits);
            C("accuracy", c.Accuracy);
            C("headshot_hit_share", c.HeadshotHitShare);
            C("kills", c.Kills);
            C("median_reaction_time_ms", c.MedianReactionTimeMs);
            C("accepted_engagements", c.AcceptedEngagements);
            C("engagements", c.Engagements);
            C("counter_strafe_rate", c.CounterStrafeRate);
            C("counter_strafe_leetify_ratio", c.CounterStrafeLeetifyRatio);
            C("counter_strafe_accurate_ratio", c.CounterStrafeAccurateRatio);
            C("crosshair_median_deg", c.CrosshairMedianDeg);
            C("crosshair_within5_share", c.CrosshairWithin5Share);
            C("stress_to_calm_ratio", c.StressToCalmRatio);
            C("scoped_median_reaction_time_ms", c.ScopedMedianReactionTimeMs);
            C("scoped_jitter_rms_deg", c.ScopedJitterRmsDeg);
        }

        if (_dashboard.GetHltvRating(id) is { } h)
        {
            void H(string key, object? value) => csv.Row("hltv", key, value);
            H("rating20", h.Rating20);
            H("kast_percent", h.KastPercent);
            H("impact", h.SituationalImpact);
            H("kills_per_round", h.KillsPerRound);
            H("deaths_per_round", h.DeathsPerRound);
            H("assists_per_round", h.AssistsPerRound);
            H("adr", h.Adr);
            H("opening_kills", h.OpeningKills);
            H("opening_deaths", h.OpeningDeaths);
            H("clutch_wins", h.ClutchWins);
            H("rounds", h.Rounds);
        }

        foreach (var rec in _dashboard.GetTrainingRecommendations(id))
        {
            csv.Row("training", rec.Area + ":" + rec.Title, rec.Detail);
        }
    }

    private void Rounds(Csv csv, string id)
    {
        csv.Row("round", "result", "side", "duration_s", "kills", "deaths", "assists", "damage", "shots",
            "ct_buy", "t_buy", "ct_mean_equipment", "t_mean_equipment", "winner");
        var eco = _events.GetTeamEconomy(id)?.Rounds.ToDictionary(r => r.Round);
        foreach (var r in _events.GetRounds(id))
        {
            TeamRoundEconomyDto? e = null;
            eco?.TryGetValue(r.Round, out e);
            csv.Row(r.Round, r.Result, r.Side, r.DurationSec, r.Kills, r.Deaths, r.Assists, r.Damage, r.Shots,
                e?.CtBuyType, e?.TBuyType, e?.CtMeanEquipment, e?.TMeanEquipment, e?.Winner);
        }
    }

    private void Scoreboard(Csv csv, string id)
    {
        csv.Row("team_start_side", "team_score", "name", "is_local", "current_side", "kills", "deaths", "assists",
            "adr", "hs_percent", "entry_percent", "kast_percent", "impact", "rating20",
            "opening_kills", "opening_deaths", "clutch_wins", "clutch_kills", "top_weapon", "top_weapon_kills");
        if (_events.GetScoreboard(id) is not { } score)
        {
            return;
        }

        foreach (var team in score.Teams)
        {
            foreach (var p in team.Rows)
            {
                csv.Row(team.StartSide, team.Score, p.Name, p.IsLocal, p.CurrentSide, p.Kills, p.Deaths, p.Assists,
                    p.Adr, p.HeadshotPercent, p.EntryPercent, p.KastPercent, p.Impact, p.Rating20,
                    p.OpeningKills, p.OpeningDeaths, p.ClutchWins, p.ClutchKills, p.WeaponLabel, p.WeaponKills);
            }
        }
    }

    private void Profile(Csv csv, string id)
    {
        csv.Row("dimension", "dimension_score", "metric", "label", "unit", "raw", "score", "weight",
            "effective_weight", "contribution", "missing", "direction", "poor_anchor", "excellent_anchor", "source");
        foreach (var axis in _dashboard.GetProfileRadar(id)?.Axes ?? Array.Empty<RadarAxisDto>())
        {
            foreach (var c in axis.Components ?? Array.Empty<ProfileComponentDto>())
            {
                csv.Row(axis.Label, axis.Value, c.Metric, c.Label, c.Unit, c.Raw, c.Score, c.Weight,
                    c.EffectiveWeight, c.Contribution, c.Missing, c.Direction, c.Poor, c.Excellent, c.Source);
            }
        }
    }

    private static void Kills(Csv csv, FeaturesCatalogService.FeatureBundle bundle)
    {
        csv.Row("round", "tick", "time_s", "attacker", "attacker_steam_id", "victim", "victim_steam_id", "assister",
            "weapon", "headshot", "wallbang", "noscope", "through_smoke", "attacker_blind", "flash_assist",
            "attacker_x", "attacker_y", "attacker_z", "victim_x", "victim_y", "victim_z", "distance_units",
            "local_is_attacker", "local_is_victim");
        var p = bundle.Parsed;
        var local = bundle.Features.LocalPlayerSteamId;
        var tickRate = p?.TickRate > 0 ? p.TickRate : 64;
        foreach (var e in (p?.CombatEvents ?? new List<ParsedCombatJson>()).Where(e => e.EventType == "player_death").OrderBy(e => e.Tick))
        {
            double? dist = e is { AttackerX: { } ax, AttackerY: { } ay, VictimX: { } vx, VictimY: { } vy }
                ? Math.Round(Math.Sqrt(Math.Pow(ax - vx, 2) + Math.Pow(ay - vy, 2) + Math.Pow((e.AttackerZ ?? 0) - (e.VictimZ ?? 0), 2)), 1)
                : null;
            csv.Row(RoundOf(p!, e.Tick), e.Tick, Math.Round(e.Tick / tickRate, 2), e.AttackerName, e.AttackerSteamId, e.VictimName,
                e.VictimSteamId, e.AssisterName, e.Weapon, e.IsHeadshot, e.IsWallbang, e.IsNoScope, e.IsThroughSmoke,
                e.AttackerBlind, e.AssistedFlash, e.AttackerX, e.AttackerY, e.AttackerZ, e.VictimX, e.VictimY, e.VictimZ, dist,
                local is not null && e.AttackerSteamId == local, local is not null && e.VictimSteamId == local);
        }
    }

    private static void Shots(Csv csv, FeaturesCatalogService.FeatureBundle bundle)
    {
        csv.Row("round", "tick", "time_s", "weapon", "x", "y", "z");
        var p = bundle.Parsed;
        var local = bundle.Features.LocalPlayerSteamId;
        if (p is null || local is null)
        {
            return;
        }

        var tickRate = p.TickRate > 0 ? p.TickRate : 64;
        foreach (var f in (p.WeaponFireEvents ?? new List<ParsedFireJson>()).Where(f => f.SteamId == local).OrderBy(f => f.Tick))
        {
            csv.Row(RoundOf(p, f.Tick), f.Tick, Math.Round(f.Tick / tickRate, 2), f.Weapon, f.X, f.Y, f.Z);
        }
    }

    private static void Reaction(Csv csv, FeaturesCatalogService.FeatureBundle bundle)
    {
        csv.Row("round", "spotted_onset_tick", "reaction_time_ms", "disposition", "engagement_id", "enemy_steam_id");
        var p = bundle.Parsed;
        foreach (var s in bundle.Features.ReactionTime?.Samples ?? new List<RtSampleJson>())
        {
            csv.Row(p is null ? null : RoundOf(p, s.SpottedOnsetTick), s.SpottedOnsetTick, s.ReactionTimeMs, s.Disposition,
                s.EngagementId, s.EnemySteamId);
        }
    }

    private void Timeline(Csv csv, string id)
    {
        csv.Row("round", "time_s", "kind", "title", "details");
        foreach (var r in _events.GetRounds(id))
        {
            var tl = _events.GetRoundTimeline(id, r.Round);
            foreach (var item in tl?.Clusters.SelectMany(c => c.Items).OrderBy(i => i.T) ?? Enumerable.Empty<TimelineItemDto>())
            {
                csv.Row(r.Round, item.T, item.Kind, item.Title, string.Join(" | ", item.Lines.Select(l => $"{l.Label}: {l.Value}")));
            }
        }
    }

    private void Sync(Csv csv, string id)
    {
        csv.Row("gate", "actual", "limit", "passed", "unit");
        foreach (var g in _dashboard.GetSyncReport(id)?.Gates ?? Array.Empty<SyncGateRowDto>())
        {
            csv.Row(g.Name, g.Actual, g.Limit, g.Passed, g.Unit);
        }
    }

    private static int? RoundOf(ParsedDemoMinimalJson p, int tick)
    {
        foreach (var end in (p.RoundEndEvents ?? new List<ParsedRoundEndJson>()).OrderBy(e => e.Tick))
        {
            if (tick <= end.Tick)
            {
                return end.RoundIndex;
            }
        }

        return null;
    }

    private static string Safe(string s) =>
        new string(s.Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_').ToArray()).Trim('_');

    private sealed class Csv
    {
        private readonly StringBuilder _sb = new();

        public void Row(params object?[] cells)
        {
            for (var i = 0; i < cells.Length; i++)
            {
                if (i > 0)
                {
                    _sb.Append(',');
                }

                _sb.Append(Cell(cells[i]));
            }

            _sb.Append("\r\n");
        }

        public override string ToString() => _sb.ToString();

        private static string Cell(object? v)
        {
            var s = v switch
            {
                null => "",
                bool b => b ? "1" : "0",
                double d => double.IsFinite(d) ? Math.Round(d, 4).ToString(Inv) : "",
                float f => float.IsFinite(f) ? Math.Round(f, 4).ToString(Inv) : "",
                IFormattable f => f.ToString(null, Inv),
                _ => v.ToString() ?? ""
            };
            return s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }
    }
}

/// <summary>Endpoints added for the dashboard replay and exports (kept apart from Program.cs).</summary>
internal static class PanelEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/features/{sessionId}/rounds/{roundNumber:int}/replay",
            (string sessionId, int roundNumber, RoundReplayService replay) =>
                replay.GetReplay(sessionId, roundNumber) is { } dto ? Results.Ok(dto) : Results.NotFound());

        app.MapGet("/api/features/{sessionId}/export.zip", (string sessionId, MatchExportService export) =>
            export.Zip(sessionId) is { } bytes
                ? Results.File(bytes, "application/zip", export.FileStem(sessionId) + "_csv.zip")
                : Results.NotFound());

        app.MapGet("/api/features/{sessionId}/export/{table}.csv", (string sessionId, string table, MatchExportService export) =>
        {
            if (!MatchExportService.IsTable(table) || export.Table(sessionId, table) is not { } text)
            {
                return Results.NotFound();
            }

            var bytes = new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(text)).ToArray();
            return Results.File(bytes, "text/csv; charset=utf-8", $"{export.FileStem(sessionId)}_{table}.csv");
        });
    }
}
