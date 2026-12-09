using System.Text.Json;
using System.Text.Json.Serialization;

namespace AimDNA.Starter;

/// <summary>
/// Declares that a .dem (or its parsed JSON) and a mouse log belong to the same recording session.
/// Required before fusion / RT so unpaired opportunistic demos are not treated as valid.
/// </summary>
internal sealed class PairManifest
{
    public const string CurrentSchemaVersion = "1";

    public string SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>Shared session id (typically mouse log SessionGuid).</summary>
    public Guid SessionId { get; init; }

    /// <summary>Anonymised participant id (P01, P02, …). Optional; not used by integrity checks.</summary>
    public string? ParticipantId { get; init; }

    public ulong? LocalPlayerSteamId { get; init; }

    public string? MapName { get; init; }

    public string? DemoPath { get; init; }

    public string? ParsedDemoJsonPath { get; init; }

    public string MouseLogPath { get; init; } = string.Empty;

    public string? KeyboardLogPath { get; init; }

    /// <summary>Optional wall-clock window claimed for the session (UTC).</summary>
    public DateTimeOffset? SessionStartUtc { get; init; }

    public DateTimeOffset? SessionEndUtc { get; init; }

    public string? Notes { get; init; }

    /// <summary>In-game resolution / aspect for this session; overrides the mouse log header when set.</summary>
    public DisplayProfile? Display { get; init; }

    public static async Task<PairManifest> LoadAsync(string path, CancellationToken ct = default)
    {
        var json = await File.ReadAllTextAsync(path, ct);
        var manifest = JsonSerializer.Deserialize<PairManifest>(json, JsonOptions);
        if (manifest is null)
        {
            throw new InvalidOperationException($"Could not deserialize pair manifest: {path}");
        }

        return manifest;
    }

    /// <summary>Copy whose relative file paths are resolved against <paramref name="baseDirectory"/> (the manifest's folder).</summary>
    public PairManifest WithPathsRelativeTo(string baseDirectory)
    {
        string? Resolve(string? p) =>
            string.IsNullOrWhiteSpace(p) || Path.IsPathRooted(p) ? p : Path.GetFullPath(Path.Combine(baseDirectory, p));

        return new PairManifest
        {
            SchemaVersion = SchemaVersion,
            SessionId = SessionId,
            ParticipantId = ParticipantId,
            LocalPlayerSteamId = LocalPlayerSteamId,
            MapName = MapName,
            DemoPath = Resolve(DemoPath),
            ParsedDemoJsonPath = Resolve(ParsedDemoJsonPath),
            MouseLogPath = Resolve(MouseLogPath) ?? string.Empty,
            KeyboardLogPath = Resolve(KeyboardLogPath),
            SessionStartUtc = SessionStartUtc,
            SessionEndUtc = SessionEndUtc,
            Notes = Notes,
            Display = Display
        };
    }

    public async Task SaveAsync(string path, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(this, JsonOptions);
        await File.WriteAllTextAsync(path, json, ct);
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = null,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}

internal sealed record PairIntegrityResult(
    bool Passed,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    Guid? MouseSessionGuid,
    long? MouseEpochStartMs,
    long? MouseEpochEndMs);

/// <summary>
/// Minimal integrity checks: files exist, mouse session GUID matches manifest, optional map/time overlap.
/// </summary>
internal static class PairIntegrityChecker
{
    public static PairIntegrityResult Check(
        PairManifest manifest,
        Func<string, (Guid SessionGuid, long? EpochStartMs, long? EpochEndMs)> readMouseSession)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        if (manifest.SessionId == Guid.Empty)
        {
            errors.Add("Manifest SessionId is empty.");
        }

        if (string.IsNullOrWhiteSpace(manifest.MouseLogPath) || !File.Exists(manifest.MouseLogPath))
        {
            errors.Add($"Mouse log missing: {manifest.MouseLogPath}");
        }

        var hasDemo = !string.IsNullOrWhiteSpace(manifest.DemoPath) && File.Exists(manifest.DemoPath!);
        var hasParsed = !string.IsNullOrWhiteSpace(manifest.ParsedDemoJsonPath) &&
                        File.Exists(manifest.ParsedDemoJsonPath!);
        if (!hasDemo && !hasParsed)
        {
            errors.Add("Neither DemoPath nor ParsedDemoJsonPath points to an existing file.");
        }

        if (!string.IsNullOrWhiteSpace(manifest.KeyboardLogPath) && !File.Exists(manifest.KeyboardLogPath))
        {
            errors.Add($"Keyboard log missing: {manifest.KeyboardLogPath}");
        }

        Guid? mouseGuid = null;
        long? epochStart = null;
        long? epochEnd = null;

        if (errors.Count == 0 || File.Exists(manifest.MouseLogPath))
        {
            try
            {
                var mouse = readMouseSession(manifest.MouseLogPath);
                mouseGuid = mouse.SessionGuid;
                epochStart = mouse.EpochStartMs;
                epochEnd = mouse.EpochEndMs;

                if (manifest.SessionId != Guid.Empty && mouse.SessionGuid != manifest.SessionId)
                {
                    errors.Add(
                        $"Session mismatch: manifest SessionId={manifest.SessionId:N} but mouse log SessionGuid={mouse.SessionGuid:N}.");
                }

                if (manifest.SessionStartUtc.HasValue &&
                    manifest.SessionEndUtc.HasValue &&
                    mouse.EpochStartMs.HasValue &&
                    mouse.EpochEndMs.HasValue)
                {
                    var logStart = DateTimeOffset.FromUnixTimeMilliseconds(mouse.EpochStartMs.Value);
                    var logEnd = DateTimeOffset.FromUnixTimeMilliseconds(mouse.EpochEndMs.Value);
                    var overlapStart = manifest.SessionStartUtc.Value > logStart
                        ? manifest.SessionStartUtc.Value
                        : logStart;
                    var overlapEnd = manifest.SessionEndUtc.Value < logEnd
                        ? manifest.SessionEndUtc.Value
                        : logEnd;
                    if (overlapEnd <= overlapStart)
                    {
                        errors.Add(
                            "UTC overlap check failed: manifest session window does not overlap mouse log epoch range.");
                    }
                }
                else if (manifest.SessionStartUtc.HasValue || manifest.SessionEndUtc.HasValue)
                {
                    warnings.Add("Manifest has partial session UTC bounds; overlap check skipped.");
                }
            }
            catch (Exception ex)
            {
                errors.Add($"Failed to read mouse log session header: {ex.Message}");
            }
        }

        return new PairIntegrityResult(
            Passed: errors.Count == 0,
            Errors: errors,
            Warnings: warnings,
            MouseSessionGuid: mouseGuid,
            MouseEpochStartMs: epochStart,
            MouseEpochEndMs: epochEnd);
    }
}
