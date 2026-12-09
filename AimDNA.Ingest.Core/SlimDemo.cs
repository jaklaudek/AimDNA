using System.Text.Json;
using System.Text.Json.Serialization;

namespace AimDNA.Ingest;

/// <summary>
/// The parts of the Go parser's output the dashboard needs. The 189 MB original is dominated by
/// <c>PlayerStateSamples</c>, which is skipped while streaming and never stored.
/// </summary>
public sealed class SlimDemoDocument
{
    public string? MapName { get; set; }
    public double? TickRate { get; set; }
    public int? TickCount { get; set; }
    public double? PlaybackTimeSeconds { get; set; }
    public int? GameType { get; set; }
    public int? GameMode { get; set; }
    public string? GameModeLabel { get; set; }
    public JsonElement? RoundStartTicks { get; set; }
    public JsonElement? BehavioralProfiles { get; set; }
    public JsonElement? Players { get; set; }
    public JsonElement? WeaponFireEvents { get; set; }
    public JsonElement? CombatEvents { get; set; }
    public JsonElement? UtilityEvents { get; set; }
    public JsonElement? ObjectiveEvents { get; set; }
    public JsonElement? GrenadeEvents { get; set; }
    public JsonElement? EconomySnapshots { get; set; }
    public JsonElement? RoundEndEvents { get; set; }
}

public static class SlimDemo
{
    private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string ExtractFromFile(string parsedDemoJsonPath)
    {
        using var stream = File.OpenRead(parsedDemoJsonPath);
        return Extract(stream);
    }

    public static string Extract(Stream parsedDemoJson)
    {
        var doc = JsonSerializer.Deserialize<SlimDemoDocument>(parsedDemoJson, ReadOptions)
                  ?? throw new InvalidDataException("Parsed demo JSON is empty.");
        return JsonSerializer.Serialize(doc, WriteOptions);
    }
}
