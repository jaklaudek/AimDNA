using System.Globalization;
using System.Text;
using System.Text.Json;

namespace AimDNA.Starter;

internal sealed class BehavioralProfilingService
{
    public async Task<BehavioralProfilingOutput> GenerateReportFromParsedAsync(
        string parsedDemoJsonPath,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(parsedDemoJsonPath))
        {
            throw new FileNotFoundException("Parsed demo JSON does not exist.", parsedDemoJsonPath);
        }

        var parsed = await LoadParsedAsync(parsedDemoJsonPath, cancellationToken);
        Directory.CreateDirectory(outputDirectory);

        // Profiles include bots (SteamId 0) since the parser keys players by UserId.
        var localProfile = (parsed.BehavioralProfiles ?? Array.Empty<Cs2BehavioralProfileDemo>())
            .OrderByDescending(x => x.SteamId != 0)
            .ThenByDescending(x => x.Adr)
            .FirstOrDefault();
        var localSteamId = localProfile?.SteamId;

        var roundStarts = (parsed.RoundStartTicks ?? Array.Empty<int>()).OrderBy(x => x).ToList();
        var weaponFires = (parsed.WeaponFireEvents ?? Array.Empty<Cs2WeaponFireEvent>())
            .Where(x => !localSteamId.HasValue || x.SteamId == localSteamId.Value)
            .Where(x => x.Tick.HasValue)
            .OrderBy(x => x.Tick!.Value)
            .ToList();
        var combats = (parsed.CombatEvents ?? Array.Empty<Cs2CombatEvent>())
            .Where(x => !localSteamId.HasValue || x.AttackerSteamId == localSteamId.Value || x.VictimSteamId == localSteamId.Value)
            .Where(x => x.Tick.HasValue)
            .OrderBy(x => x.Tick!.Value)
            .ToList();

        var series = BuildSeriesRowsFromParsed(weaponFires, combats, roundStarts, localSteamId);
        var minTick = series.Count == 0 ? 0 : series.Min(x => x.Tick);
        var maxTick = series.Count == 0 ? 0 : series.Max(x => x.Tick);

        var aggression = localProfile is null ? 50d : ClampScore(localProfile.EntryIndexPercent);
        var mechanical = localProfile is null ? 50d : ClampScore(30d + localProfile.EstimatedAccuracyPercent * 0.7d);
        var composure = localProfile is null ? 50d : ClampScore(100d - (series.Average(x => x.StressProxy) * 8d));
        var teamwork = localProfile is null
            ? 50d
            : ClampScore(40d + localProfile.FlashCount * 2d + localProfile.BombDefuses * 10d + localProfile.BombPlants * 8d);
        var archetype = ResolveArchetype(aggression, mechanical, composure, localProfile);

        var report = new BehavioralProfilingReport(
            GeneratedAtUtc: DateTimeOffset.UtcNow,
            Source: new BehavioralSourceInfo(
                ParsedDemoJsonPath: parsedDemoJsonPath,
                FusedJsonPath: null,
                MapName: parsed.MapName,
                LocalPlayerSteamId: localSteamId,
                TickRangeStart: minTick,
                TickRangeEnd: maxTick,
                TickSpan: Math.Max(0, maxTick - minTick)),
            Sync: new SyncQuality(
                Mode: "demo_only",
                PairCount: weaponFires.Count,
                MatchedPairCount: 0,
                UnmatchedPairCount: 0,
                MatchCoveragePercent: 0d,
                MedianAbsDeltaMs: 0d,
                P90AbsDeltaMs: 0d,
                P95AbsDeltaMs: 0d),
            Score: new BehavioralScoreCard(
                Mechanika: mechanical,
                Agresja: aggression,
                Opanowanie: composure,
                Wspolpraca: teamwork,
                Archetyp: archetype),
            DemoAggregate: localProfile is null
                ? null
                : new DemoAggregateStats(
                    Kills: localProfile.Kills,
                    Deaths: localProfile.Deaths,
                    Adr: localProfile.Adr,
                    HeadshotPercent: localProfile.HeadshotPercent,
                    FlashCount: localProfile.FlashCount,
                    BombPlants: localProfile.BombPlants,
                    BombDefuses: localProfile.BombDefuses),
            TimeSeries: series);

        var stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        var baseName = $"behavioral_profile_demo_only_{Path.GetFileNameWithoutExtension(parsedDemoJsonPath)}_{stamp}";
        var jsonPath = Path.Combine(outputDirectory, $"{baseName}.json");
        var csvPath = Path.Combine(outputDirectory, $"{baseName}.csv");
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(jsonPath, json, cancellationToken);
        await File.WriteAllTextAsync(csvPath, BuildCsv(series), cancellationToken);

        return new BehavioralProfilingOutput(jsonPath, csvPath, report);
    }

    public async Task<BehavioralProfilingOutput> GenerateReportAsync(
        string fusedJsonPath,
        string outputDirectory,
        string? parsedDemoJsonPathOverride = null,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(fusedJsonPath))
        {
            throw new FileNotFoundException("Fused JSON does not exist.", fusedJsonPath);
        }

        var fused = await LoadFusedAsync(fusedJsonPath, cancellationToken);
        var parsedPath = !string.IsNullOrWhiteSpace(parsedDemoJsonPathOverride)
            ? parsedDemoJsonPathOverride
            : fused.ParsedDemoJsonPath;
        if (string.IsNullOrWhiteSpace(parsedPath) || !File.Exists(parsedPath))
        {
            throw new FileNotFoundException(
                "Nie znaleziono pliku parsed demo JSON. Podaj poprawny plik lub upewnij się, że fused JSON zawiera poprawną ścieżkę.");
        }

        var parsed = await LoadParsedAsync(parsedPath, cancellationToken);
        Directory.CreateDirectory(outputDirectory);

        var matchedPairs = (fused.Pairs ?? Array.Empty<FusedShotPair>())
            .Where(p => string.Equals(p.MatchStatus, "matched", StringComparison.OrdinalIgnoreCase))
            .Where(p => p.ClickDeltaMs.HasValue && p.NearestClickQpc.HasValue)
            .OrderBy(p => p.Tick)
            .ToList();

        var allPairs = (fused.Pairs ?? Array.Empty<FusedShotPair>()).OrderBy(p => p.Tick).ToList();
        if (allPairs.Count == 0)
        {
            throw new InvalidOperationException("Fused JSON nie zawiera par zdarzeń.");
        }

        var localSteamId = ResolveSteamId(fused, matchedPairs);
        var combatEvents = (parsed.CombatEvents ?? Array.Empty<Cs2CombatEvent>()).ToList();
        var roundStarts = (parsed.RoundStartTicks ?? Array.Empty<int>()).OrderBy(x => x).ToList();
        var ticks = allPairs.Select(x => x.Tick).ToList();
        var minTick = ticks.Min();
        var maxTick = ticks.Max();
        var tickSpan = Math.Max(1, maxTick - minTick);

        var series = BuildSeriesRows(allPairs, roundStarts, combatEvents, localSteamId);

        // Only the first shot of a trigger pull can carry a click, so bursts must not dilute coverage.
        var pairableCount = allPairs.Count(p => !string.Equals(p.MatchStatus, "in_burst", StringComparison.OrdinalIgnoreCase));
        var deltaAbs = matchedPairs.Select(p => Math.Abs(p.ClickDeltaMs!.Value)).OrderBy(x => x).ToList();
        var syncQuality = new SyncQuality(
            Mode: fused.MatchingMode ?? "fused",
            PairCount: pairableCount,
            MatchedPairCount: matchedPairs.Count,
            UnmatchedPairCount: pairableCount - matchedPairs.Count,
            MatchCoveragePercent: pairableCount == 0 ? 0d : matchedPairs.Count * 100d / pairableCount,
            MedianAbsDeltaMs: Percentile(deltaAbs, 0.5),
            P90AbsDeltaMs: Percentile(deltaAbs, 0.9),
            P95AbsDeltaMs: Percentile(deltaAbs, 0.95));

        var profileFromDemo = localSteamId.HasValue
            ? (parsed.BehavioralProfiles ?? Array.Empty<Cs2BehavioralProfileDemo>())
                .FirstOrDefault(x => x.SteamId == localSteamId.Value)
            : null;

        var mechanical = ClampScore(100d - (syncQuality.P90AbsDeltaMs / 5d));
        var aggression = profileFromDemo is null
            ? ClampScore(series.Average(x => x.ApmEstimate / 4d))
            : ClampScore(profileFromDemo.EntryIndexPercent);
        var composure = ClampScore(100d - (series.Average(x => x.StressProxy) * 10d));
        var teamwork = profileFromDemo is null
            ? 50d
            : ClampScore(40d + profileFromDemo.FlashCount * 2d + profileFromDemo.BombDefuses * 10d + profileFromDemo.BombPlants * 8d);

        var archetype = ResolveArchetype(aggression, mechanical, composure, profileFromDemo);

        var report = new BehavioralProfilingReport(
            GeneratedAtUtc: DateTimeOffset.UtcNow,
            Source: new BehavioralSourceInfo(
                ParsedDemoJsonPath: parsedPath,
                FusedJsonPath: fusedJsonPath,
                MapName: parsed.MapName,
                LocalPlayerSteamId: localSteamId,
                TickRangeStart: minTick,
                TickRangeEnd: maxTick,
                TickSpan: tickSpan),
            Sync: syncQuality,
            Score: new BehavioralScoreCard(
                Mechanika: mechanical,
                Agresja: aggression,
                Opanowanie: composure,
                Wspolpraca: teamwork,
                Archetyp: archetype),
            DemoAggregate: profileFromDemo is null
                ? null
                : new DemoAggregateStats(
                    Kills: profileFromDemo.Kills,
                    Deaths: profileFromDemo.Deaths,
                    Adr: profileFromDemo.Adr,
                    HeadshotPercent: profileFromDemo.HeadshotPercent,
                    FlashCount: profileFromDemo.FlashCount,
                    BombPlants: profileFromDemo.BombPlants,
                    BombDefuses: profileFromDemo.BombDefuses),
            TimeSeries: series);

        var stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        var baseName = $"behavioral_profile_{Path.GetFileNameWithoutExtension(fusedJsonPath)}_{stamp}";
        var jsonPath = Path.Combine(outputDirectory, $"{baseName}.json");
        var csvPath = Path.Combine(outputDirectory, $"{baseName}.csv");

        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(jsonPath, json, cancellationToken);
        await File.WriteAllTextAsync(csvPath, BuildCsv(series), cancellationToken);

        return new BehavioralProfilingOutput(jsonPath, csvPath, report);
    }

    private static async Task<Cs2FusionResult> LoadFusedAsync(string path, CancellationToken ct)
    {
        var json = await File.ReadAllTextAsync(path, ct);
        var parsed = JsonSerializer.Deserialize<Cs2FusionResult>(json);
        return parsed ?? throw new InvalidOperationException("Nie udało się odczytać JSON fuzji.");
    }

    private static async Task<Cs2DemoParseResult> LoadParsedAsync(string path, CancellationToken ct)
    {
        var json = await File.ReadAllTextAsync(path, ct);
        var parsed = JsonSerializer.Deserialize<Cs2DemoParseResult>(json);
        return parsed ?? throw new InvalidOperationException("Nie udało się odczytać JSON parsera demo.");
    }

    private static ulong? ResolveSteamId(Cs2FusionResult fused, IReadOnlyList<FusedShotPair> matchedPairs)
    {
        if (fused.LocalPlayerSteamId.HasValue && fused.LocalPlayerSteamId.Value != 0)
        {
            return fused.LocalPlayerSteamId.Value;
        }

        return matchedPairs
            .Where(x => x.SteamId.HasValue && x.SteamId.Value != 0)
            .GroupBy(x => x.SteamId!.Value)
            .OrderByDescending(g => g.Count())
            .Select(g => (ulong?)g.Key)
            .FirstOrDefault();
    }

    private static List<BehavioralTimeSeriesRow> BuildSeriesRows(
        IReadOnlyList<FusedShotPair> pairs,
        IReadOnlyList<int> roundStarts,
        IReadOnlyList<Cs2CombatEvent> combatEvents,
        ulong? localSteamId)
    {
        var result = new List<BehavioralTimeSeriesRow>(pairs.Count);
        foreach (var pair in pairs)
        {
            var round = ResolveRoundIndex(pair.Tick, roundStarts);
            var isCombat = combatEvents.Any(e => e.Tick.HasValue && Math.Abs(e.Tick.Value - pair.Tick) <= 64);
            var isDamaged = localSteamId.HasValue && combatEvents.Any(e =>
                e.EventType == "player_hurt" &&
                e.Tick.HasValue &&
                Math.Abs(e.Tick.Value - pair.Tick) <= 32 &&
                e.VictimSteamId == localSteamId.Value);

            var actionsInWindow = pair.KeyboardWindow.TotalEvents + 1; // + click
            var apm = actionsInWindow * 200d; // okno 300ms -> * (60/0.3)
            var jitterProxy = Math.Abs(pair.ClickDeltaMs ?? 0d);
            var stressProxy = (jitterProxy / 100d) + (pair.KeyboardWindow.MovementKeyDownEvents / 4d);

            result.Add(new BehavioralTimeSeriesRow(
                Tick: pair.Tick,
                RoundIndex: round,
                MatchStatus: pair.MatchStatus,
                Weapon: pair.Weapon,
                ClickDeltaMs: pair.ClickDeltaMs,
                ApmEstimate: apm,
                JitterProxy: jitterProxy,
                StressProxy: stressProxy,
                IsCombat: isCombat,
                IsDamaged: isDamaged,
                KeyboardTotalEvents: pair.KeyboardWindow.TotalEvents,
                KeyboardMovementEvents: pair.KeyboardWindow.MovementKeyDownEvents,
                KeyboardUniqueKeys: pair.KeyboardWindow.UniqueVKeys));
        }

        return result;
    }

    private static List<BehavioralTimeSeriesRow> BuildSeriesRowsFromParsed(
        IReadOnlyList<Cs2WeaponFireEvent> weaponFires,
        IReadOnlyList<Cs2CombatEvent> combatEvents,
        IReadOnlyList<int> roundStarts,
        ulong? localSteamId)
    {
        var rows = new List<BehavioralTimeSeriesRow>(weaponFires.Count);
        foreach (var fire in weaponFires)
        {
            var tick = fire.Tick ?? 0;
            var round = ResolveRoundIndex(tick, roundStarts);
            var isCombat = combatEvents.Any(e => e.Tick.HasValue && Math.Abs(e.Tick.Value - tick) <= 64);
            var isDamaged = localSteamId.HasValue && combatEvents.Any(e =>
                e.EventType == "player_hurt" &&
                e.Tick.HasValue &&
                Math.Abs(e.Tick.Value - tick) <= 32 &&
                e.VictimSteamId == localSteamId.Value);

            rows.Add(new BehavioralTimeSeriesRow(
                Tick: tick,
                RoundIndex: round,
                MatchStatus: "demo_only",
                Weapon: fire.Weapon,
                ClickDeltaMs: null,
                ApmEstimate: 0d,
                JitterProxy: 0d,
                StressProxy: isCombat ? 2d : 0.5d,
                IsCombat: isCombat,
                IsDamaged: isDamaged,
                KeyboardTotalEvents: 0,
                KeyboardMovementEvents: 0,
                KeyboardUniqueKeys: 0));
        }

        return rows;
    }

    private static int ResolveRoundIndex(int tick, IReadOnlyList<int> roundStarts)
    {
        if (roundStarts.Count == 0)
        {
            return 1;
        }

        var index = 0;
        for (var i = 0; i < roundStarts.Count; i++)
        {
            if (roundStarts[i] <= tick)
            {
                index = i + 1;
            }
            else
            {
                break;
            }
        }

        return Math.Max(1, index);
    }

    private static double Percentile(IReadOnlyList<double> sortedValues, double p)
    {
        if (sortedValues.Count == 0)
        {
            return 0d;
        }

        var idx = (int)Math.Floor((sortedValues.Count - 1) * p);
        return sortedValues[Math.Clamp(idx, 0, sortedValues.Count - 1)];
    }

    private static double ClampScore(double score) => Math.Clamp(score, 0d, 100d);

    private static string ResolveArchetype(double aggression, double mechanical, double composure, Cs2BehavioralProfileDemo? demo)
    {
        if (aggression >= 65 && mechanical >= 60)
        {
            return "Agresywny Entry Fragger";
        }

        if (composure >= 70 && (demo?.BombDefuses ?? 0) > 0)
        {
            return "Clutch Anchor";
        }

        if ((demo?.FlashCount ?? 0) >= 6)
        {
            return "Support Utility";
        }

        return "Balanced Rifler";
    }

    private static string BuildCsv(IReadOnlyList<BehavioralTimeSeriesRow> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Tick,RoundIndex,MatchStatus,Weapon,ClickDeltaMs,ApmEstimate,JitterProxy,StressProxy,IsCombat,IsDamaged,KeyboardTotalEvents,KeyboardMovementEvents,KeyboardUniqueKeys");
        foreach (var row in rows)
        {
            sb.Append(row.Tick).Append(',')
              .Append(row.RoundIndex).Append(',')
              .Append(EscapeCsv(row.MatchStatus)).Append(',')
              .Append(EscapeCsv(row.Weapon)).Append(',')
              .Append(row.ClickDeltaMs?.ToString("F4", CultureInfo.InvariantCulture) ?? "").Append(',')
              .Append(row.ApmEstimate.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
              .Append(row.JitterProxy.ToString("F4", CultureInfo.InvariantCulture)).Append(',')
              .Append(row.StressProxy.ToString("F4", CultureInfo.InvariantCulture)).Append(',')
              .Append(row.IsCombat ? "1" : "0").Append(',')
              .Append(row.IsDamaged ? "1" : "0").Append(',')
              .Append(row.KeyboardTotalEvents).Append(',')
              .Append(row.KeyboardMovementEvents).Append(',')
              .Append(row.KeyboardUniqueKeys)
              .AppendLine();
        }

        return sb.ToString();
    }

    private static string EscapeCsv(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        if (value.Contains(',') || value.Contains('"') || value.Contains('\n'))
        {
            return $"\"{value.Replace("\"", "\"\"")}\"";
        }

        return value;
    }
}

internal sealed record BehavioralProfilingOutput(
    string ReportJsonPath,
    string ReportCsvPath,
    BehavioralProfilingReport Report);

internal sealed record BehavioralProfilingReport(
    DateTimeOffset GeneratedAtUtc,
    BehavioralSourceInfo Source,
    SyncQuality Sync,
    BehavioralScoreCard Score,
    DemoAggregateStats? DemoAggregate,
    IReadOnlyList<BehavioralTimeSeriesRow> TimeSeries);

internal sealed record BehavioralSourceInfo(
    string ParsedDemoJsonPath,
    string? FusedJsonPath,
    string? MapName,
    ulong? LocalPlayerSteamId,
    int TickRangeStart,
    int TickRangeEnd,
    int TickSpan);

internal sealed record SyncQuality(
    string Mode,
    int PairCount,
    int MatchedPairCount,
    int UnmatchedPairCount,
    double MatchCoveragePercent,
    double MedianAbsDeltaMs,
    double P90AbsDeltaMs,
    double P95AbsDeltaMs);

internal sealed record BehavioralScoreCard(
    double Mechanika,
    double Agresja,
    double Opanowanie,
    double Wspolpraca,
    string Archetyp);

internal sealed record DemoAggregateStats(
    int Kills,
    int Deaths,
    double Adr,
    double HeadshotPercent,
    int FlashCount,
    int BombPlants,
    int BombDefuses);

internal sealed record BehavioralTimeSeriesRow(
    int Tick,
    int RoundIndex,
    string? MatchStatus,
    string? Weapon,
    double? ClickDeltaMs,
    double ApmEstimate,
    double JitterProxy,
    double StressProxy,
    bool IsCombat,
    bool IsDamaged,
    int KeyboardTotalEvents,
    int KeyboardMovementEvents,
    int KeyboardUniqueKeys);
