using System.Globalization;
using System.Text;
using System.Text.Json;

namespace AimDNA.Starter;

internal sealed record FeaturesBatchItem(
    string ManifestPath,
    string Name,
    string Status,
    string? FeaturesPath,
    string? Error,
    MatchFeaturesReport? Report,
    PairManifest? Manifest);

/// <summary>
/// B6: runs the features pipeline for every pair manifest (one folder per manifest under the output root) and
/// writes <c>features_summary.csv</c> — one row per match and player — plus <c>features_batch.json</c> (status per pair).
/// A failing pair becomes an <c>error</c> row; the others still run.
/// </summary>
internal static class FeaturesBatch
{
    public const string SummaryCsvName = "features_summary.csv";
    public const string BatchJsonName = "features_batch.json";

    public static IReadOnlyList<string> FindManifests(string directory) =>
        Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly)
            .Where(IsPairManifest)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static async Task<IReadOnlyList<FeaturesBatchItem>> RunAsync(
        IReadOnlyList<string> manifestPaths,
        string outputRoot,
        FeatureConfig config,
        bool writeSeriesCsv,
        bool requireIntegrityPass,
        ulong? steamIdOverride,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(outputRoot);
        var items = new List<FeaturesBatchItem>();
        foreach (var path in manifestPaths)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            PairManifest? manifest = null;
            try
            {
                manifest = (await PairManifest.LoadAsync(path, ct)).WithPathsRelativeTo(Path.GetDirectoryName(Path.GetFullPath(path))!);
                var request = new ReactionTimePipelineRequest
                {
                    DemoPath = manifest.DemoPath,
                    ParsedDemoJsonPath = manifest.ParsedDemoJsonPath,
                    MouseLogPath = manifest.MouseLogPath,
                    KeyboardLogPath = manifest.KeyboardLogPath,
                    OutputDirectory = Path.Combine(outputRoot, name),
                    LocalPlayerSteamId = steamIdOverride ?? manifest.LocalPlayerSteamId,
                    Manifest = manifest,
                    RequireIntegrityPass = requireIntegrityPass,
                    FeatureConfig = config
                };
                var output = await new FeaturesPipeline().RunAsync(request, config, writeSeriesCsv, ct);
                items.Add(new FeaturesBatchItem(path, name, output.Report.SyncPassed ? "ok" : "sync_failed", output.FeaturesPath, null, output.Report, manifest));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                items.Add(new FeaturesBatchItem(path, name, "error", null, ex.Message, null, manifest));
            }
        }

        await File.WriteAllTextAsync(Path.Combine(outputRoot, SummaryCsvName), SummaryCsv(items), ct);
        var status = items.Select(i => new { i.Name, i.ManifestPath, i.Status, i.FeaturesPath, i.Error, QualityFlags = i.Report?.QualityFlags });
        await File.WriteAllTextAsync(Path.Combine(outputRoot, BatchJsonName), JsonSerializer.Serialize(status, FeaturesPipeline.JsonOptions), ct);
        return items;
    }

    internal static readonly (string Name, Func<FeaturesBatchItem, object?> Value)[] Columns =
    {
        ("ParticipantId", i => i.Report?.ParticipantId ?? i.Manifest?.ParticipantId),
        ("SessionId", i => i.Report?.SessionId ?? i.Manifest?.SessionId),
        ("Pair", i => i.Name),
        ("Status", i => i.Status),
        ("MapName", i => i.Report?.MapName),
        ("LocalPlayerName", i => i.Report?.LocalPlayerName),
        ("LocalPlayerSteamId", i => i.Report?.LocalPlayerSteamId),
        ("SyncPassed", i => i.Report?.SyncPassed),
        ("ViewValidationPassed", i => i.Report?.ViewValidation?.Passed),
        ("ViewYawR", i => i.Report?.ViewValidation?.Yaw.Correlation),
        ("ViewYawMedianErrMovingDeg", i => i.Report?.ViewValidation?.Yaw.MedianAbsErrorMovingDeg),
        ("MedianMouseReportGapMs", i => i.Report?.MedianMouseReportGapMs),
        ("RtN", i => i.Report?.ReactionTime?.AcceptedCount),
        ("RtMedianMs", i => i.Report?.ReactionTime?.MedianAcceptedReactionTimeMs),
        ("RtMeanMs", i => i.Report?.ReactionTime?.MeanAcceptedReactionTimeMs),
        ("RtEngagements", i => i.Report?.ReactionTime?.EngagementCount),
        ("FovOnsets", i => i.Report?.FovOnsetSummary?.FovOnsets),
        ("JitterCalmWindows", i => i.Report?.Jitter?.CalmWindows),
        ("JitterCalmRmsDeg", i => i.Report?.Jitter?.CalmMedianDetrendedRmsDeg),
        ("JitterCalmReversalsPerS", i => i.Report?.Jitter?.CalmMedianReversalsPerSecond),
        ("JitterStressWindows", i => i.Report?.Jitter?.StressWindows),
        ("JitterStressToCalmRms", i => i.Report?.Jitter?.StressToCalmRmsRatio),
        ("Flicks", i => i.Report?.Overshoot?.FlickCount),
        ("FlickMedianPeakDegPerS", i => i.Report?.Overshoot?.MedianPeakSpeedDegPerSecond),
        ("MicroCorrectionRate", i => i.Report?.Overshoot?.MicroCorrectionRate),
        ("MicroCorrectionMedianDeg", i => i.Report?.Overshoot?.MedianCorrectionAmplitudeDeg),
        ("MicroCorrectionMedianMs", i => i.Report?.Overshoot?.MedianCorrectionTimeMs),
        ("AimedFlicks", i => i.Report?.Overshoot?.AimedFlickCount),
        ("AimedOvershootMedianDeg", i => i.Report?.Overshoot?.MedianTargetOvershootDeg),
        ("Shots", i => i.Report?.Combat?.Overall.Shots),
        ("Hits", i => i.Report?.Combat?.Overall.Hits),
        ("Accuracy", i => i.Report?.Combat?.Overall.Accuracy),
        ("HeadshotHitShare", i => i.Report?.Combat?.Overall.HeadshotHitShare),
        ("Kills", i => i.Report?.Combat?.Overall.Kills),
        ("FirstShots", i => i.Report?.Combat?.CounterStrafe.FirstShots),
        ("FirstShotStillRate", i => i.Report?.Combat?.CounterStrafe.FirstShotStillRate),
        ("FirstShotsAfterMoving", i => i.Report?.Combat?.CounterStrafe.FirstShotsAfterMoving),
        ("CounterStrafeRate", i => i.Report?.Combat?.CounterStrafe.CounterStrafeRate),
        ("TtkKillsWithOnset", i => i.Report?.Combat?.Ttk?.KillsWithOnset),
        ("TtkMedianMs", i => i.Report?.Combat?.Ttk?.MedianTtkMs),
        ("CrosshairEngagements", i => i.Report?.Combat?.CrosshairPlacement?.Engagements),
        ("CrosshairMedianDeg", i => i.Report?.Combat?.CrosshairPlacement?.MedianAngleDeg),
        ("CrosshairShareWithin5Deg", i => i.Report?.Combat?.CrosshairPlacement?.ShareWithin5Deg),
        ("ApmAll", i => Apm(i, InputActivity.AllPhases)),
        ("ApmFreezeTime", i => Apm(i, RoundPhase.FreezeTime)),
        ("ApmRoundLive", i => Apm(i, RoundPhase.RoundLive)),
        ("ApmEngagement", i => Apm(i, InputActivity.EngagementPhase)),
        ("KeyDwellMedianMs", i => i.Report?.InputActivity?.MedianDwellMs),
        ("KeyFlightMedianMs", i => i.Report?.InputActivity?.MedianFlightMs),
        ("KeyOverlapShare", i => i.Report?.InputActivity?.OverlapShare),
        ("EconomyRounds", i => i.Report?.Economy?.RoundsWithEconomy),
        ("ForceBuys", i => i.Report?.Economy?.ForceBuys),
        ("Saves", i => i.Report?.Economy?.Saves),
        ("MisalignedWithTeam", i => i.Report?.Economy?.MisalignedWithTeam),
        ("MeanEquipmentVsTeam", i => i.Report?.Economy?.MeanEquipmentVsTeam),
        ("QualityFlags", i => i.Report is null ? null : string.Join(';', i.Report.QualityFlags)),
        ("Error", i => i.Error),
    };

    internal static string SummaryCsv(IReadOnlyList<FeaturesBatchItem> items)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',', Columns.Select(c => c.Name)));
        foreach (var item in items)
        {
            sb.AppendLine(string.Join(',', Columns.Select(c => Cell(c.Value(item)))));
        }

        return sb.ToString();
    }

    private static double? Apm(FeaturesBatchItem i, string phase) =>
        i.Report?.InputActivity?.Phases.FirstOrDefault(p => p.Phase == phase)?.Apm;

    private static string Cell(object? value)
    {
        var s = value switch
        {
            null => string.Empty,
            bool b => b ? "1" : "0",
            double d => d.ToString("R", CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty
        };
        return s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    private static bool IsPairManifest(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty("MouseLogPath", out var m) && m.ValueKind == JsonValueKind.String &&
                   doc.RootElement.TryGetProperty("SessionId", out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
