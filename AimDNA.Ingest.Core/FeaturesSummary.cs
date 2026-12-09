using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AimDNA.Ingest;

/// <summary>Headline values pulled out of a <c>cs2_features_*.json</c> document for list views and trends.</summary>
public sealed class FeaturesSummary
{
    public string SchemaVersion { get; set; } = "unknown";
    public string? ConfigSchemaVersion { get; set; }
    public bool SyncPassed { get; set; }
    public string? SyncFailureReason { get; set; }
    public ulong? LocalSteamId { get; set; }
    public string? LocalName { get; set; }
    public string? MapName { get; set; }
    public double? Overall { get; set; }
    public string? Archetype { get; set; }
    public string? ProfileJson { get; set; }
    public Dictionary<string, double> Metrics { get; } = new();

    public static FeaturesSummary Parse(string featuresJson)
    {
        var summary = new FeaturesSummary();
        using var doc = JsonDocument.Parse(featuresJson);
        var root = doc.RootElement;
        summary.SchemaVersion = Str(root, "SchemaVersion") ?? "unknown";
        summary.ConfigSchemaVersion = Str(root, "ConfigSchemaVersion");
        summary.MapName = Str(root, "MapName");
        summary.LocalName = Str(root, "LocalPlayerName");
        summary.LocalSteamId = root.TryGetProperty("LocalPlayerSteamId", out var sid) && sid.ValueKind == JsonValueKind.Number && sid.TryGetUInt64(out var id)
            ? id
            : null;
        summary.SyncPassed = root.TryGetProperty("SyncPassed", out var sp) && sp.ValueKind == JsonValueKind.True;
        if (root.TryGetProperty("SyncReport", out var report) && report.ValueKind == JsonValueKind.Object)
        {
            summary.SyncFailureReason = Str(report, "FailureReason");
        }

        if (root.TryGetProperty("Profile", out var profile) && profile.ValueKind == JsonValueKind.Object)
        {
            summary.ProfileJson = profile.GetRawText();
            summary.Overall = Num(profile, "Overall");
            summary.Archetype = Str(profile, "Archetype");
            Add(summary, "profile.overall", Num(profile, "Overall"));
            Add(summary, "profile.tilt", Num(profile, "TiltMeter"));
            if (profile.TryGetProperty("Dimensions", out var dims) && dims.ValueKind == JsonValueKind.Object)
            {
                foreach (var (key, name) in new[]
                         {
                             ("Psychomotor", "dim.psychomotor"), ("Tactical", "dim.tactical"), ("Combat", "dim.combat"),
                             ("StressTilt", "dim.stress_tilt"), ("Strategic", "dim.strategic")
                         })
                {
                    Add(summary, name, Num(dims, key));
                }
            }
        }

        Add(summary, "combat.accuracy", Path(root, "Combat", "Overall", "Accuracy"));
        Add(summary, "combat.headshot_hit_share", Path(root, "Combat", "Overall", "HeadshotHitShare"));
        Add(summary, "combat.counter_strafe_rate", Path(root, "Combat", "CounterStrafe", "CounterStrafeRate"));
        Add(summary, "combat.crosshair_median_deg", Path(root, "Combat", "CrosshairPlacement", "MedianAngleDeg"));
        Add(summary, "rt.median_ms", Path(root, "ReactionTime", "MedianAcceptedReactionTimeMs"));
        Add(summary, "jitter.stress_to_calm", Path(root, "Jitter", "StressToCalmRmsRatio"));
        Add(summary, "analysis.spray.vertical_ratio", Path(root, "Analysis", "Spray", "MedianVerticalCompensationRatio"));
        Add(summary, "analysis.spray.hit_rate_first3", Path(root, "Analysis", "Spray", "HitRateFirst3"));
        Add(summary, "analysis.placement.score", Path(root, "Analysis", "CrosshairPlacement", "Score"));
        Add(summary, "analysis.placement.median_pitch_deg", Path(root, "Analysis", "CrosshairPlacement", "MedianPitchOffsetDeg"));
        Add(summary, "analysis.flick.median_gain", Path(root, "Analysis", "FlickTendency", "MedianGain"));
        Add(summary, "analysis.fatigue.worse_signals", Path(root, "Analysis", "Fatigue", "WorseSignals"));
        Add(summary, "analysis.fatigue.tendency_signals", Path(root, "Analysis", "Fatigue", "TendencySignals"));
        Add(summary, "combat.counter_strafe_good_ratio", Path(root, "Combat", "CounterStrafe", "LeetifyStyle", "GoodRatio"));
        return summary;
    }

    /// <summary>Compact JSON with the metrics, stored in <c>match_features.summary_json</c>.</summary>
    public string ToSummaryJson()
    {
        var obj = new JsonObject
        {
            ["schemaVersion"] = SchemaVersion,
            ["syncPassed"] = SyncPassed,
            ["overall"] = Overall,
            ["archetype"] = Archetype
        };
        var metrics = new JsonObject();
        foreach (var (key, value) in Metrics.OrderBy(m => m.Key, StringComparer.Ordinal))
        {
            metrics[key] = Math.Round(value, 4);
        }

        obj["metrics"] = metrics;
        return obj.ToJsonString();
    }

    /// <summary>Valid features document for a match that has no usable mouse data (demo-only).</summary>
    public static string BuildDemoOnlyDocument(string? mapName, string? localName, ulong? localSteamId, string reason)
    {
        var obj = new JsonObject
        {
            ["SchemaVersion"] = DemoOnlySchema,
            ["MapName"] = mapName,
            ["LocalPlayerName"] = localName,
            ["LocalPlayerSteamId"] = localSteamId is null ? null : JsonValue.Create(localSteamId.Value),
            ["SyncPassed"] = false,
            ["ExcludedFromRt"] = true,
            ["QualityFlags"] = new JsonArray(reason)
        };
        return obj.ToJsonString();
    }

    public const string DemoOnlySchema = "demo-only";

    private static void Add(FeaturesSummary s, string name, double? value)
    {
        if (value is { } v && double.IsFinite(v))
        {
            s.Metrics[name] = v;
        }
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static double? Path(JsonElement root, params string[] path)
    {
        var cur = root;
        foreach (var segment in path[..^1])
        {
            if (!cur.TryGetProperty(segment, out cur) || cur.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
        }

        return Num(cur, path[^1]);
    }

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{SchemaVersion} overall={Overall}");
}
