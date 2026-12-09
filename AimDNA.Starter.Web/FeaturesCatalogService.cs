using System.Text.Json;
using AimDNA.Ingest;

namespace AimDNA.Starter.Web;

internal sealed class FeaturesCatalogService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new NullTolerantDoubleConverter(), new NullTolerantFloatConverter(), new NullTolerantInt32Converter() }
    };

    /// <summary>Documents written from NaN/Infinity metrics contain <c>null</c> where the DTOs expect a number; read it as 0.</summary>
    private sealed class NullTolerantDoubleConverter : System.Text.Json.Serialization.JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.Null ? 0 : reader.GetDouble();

        public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
    }

    private sealed class NullTolerantFloatConverter : System.Text.Json.Serialization.JsonConverter<float>
    {
        public override float Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.Null ? 0 : reader.GetSingle();

        public override void Write(Utf8JsonWriter writer, float value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
    }

    private sealed class NullTolerantInt32Converter : System.Text.Json.Serialization.JsonConverter<int>
    {
        public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.Null ? 0 : reader.GetInt32();

        public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
    }

    private readonly string _featuresDirectory;
    private readonly object _sync = new();
    private DateTime _lastRefreshUtc = DateTime.MinValue;
    private Dictionary<string, FeatureBundle> _bundlesById = new(StringComparer.OrdinalIgnoreCase);

    private readonly string _databasePath;
    private readonly object _dbSync = new();
    private MatchStore? _store;
    private JobQueue? _queue;
    private DateTime _dbCheckedUtc = DateTime.MinValue;
    private string? _dbToken;
    private IReadOnlyList<MatchSummaryRow> _dbRows = Array.Empty<MatchSummaryRow>();
    private readonly Dictionary<string, FeatureBundle> _dbBundles = new(StringComparer.OrdinalIgnoreCase);

    private readonly ILogger<FeaturesCatalogService>? _logger;
    // Directory is rescanned every few seconds; warn once per file version, not on every refresh.
    private readonly HashSet<string> _warned = new(StringComparer.OrdinalIgnoreCase);

    public FeaturesCatalogService(IConfiguration configuration, ILogger<FeaturesCatalogService>? logger = null)
    {
        _logger = logger;
        _featuresDirectory = configuration["FeaturesDataDirectory"] ?? string.Empty;
        var configured = configuration["DatabasePath"];
        _databasePath = string.IsNullOrWhiteSpace(configured) ? IngestSettings.DefaultDatabasePath() : configured;
    }

    /// <summary>True when the SQLite match database exists and holds at least one match (it then replaces the JSON folder).</summary>
    public bool UsesDatabase => DbRows().Count > 0;

    public string DatabasePath => _databasePath;

    public IReadOnlyList<MatchSummaryRow> DbRows()
    {
        lock (_dbSync)
        {
            if (DateTime.UtcNow - _dbCheckedUtc < TimeSpan.FromSeconds(2))
            {
                return _dbRows;
            }

            _dbCheckedUtc = DateTime.UtcNow;
            try
            {
                if (_store is null && IngestDb.OpenReadOnly(_databasePath) is { } db)
                {
                    _store = new MatchStore(db);
                    _queue = new JobQueue(db);
                }

                if (_store is null)
                {
                    _dbRows = Array.Empty<MatchSummaryRow>();
                    return _dbRows;
                }

                var token = _store.ChangeToken();
                if (token != _dbToken)
                {
                    _dbRows = _store.ListMatches();
                    _dbToken = token;
                }
            }
            catch
            {
                _store = null;
                _dbRows = Array.Empty<MatchSummaryRow>();
            }

            return _dbRows;
        }
    }

    /// <summary>Active (not finished) import jobs for the match list page; empty when the database is missing.</summary>
    public IReadOnlyList<IngestJob> ActiveJobs()
    {
        _ = DbRows();
        try
        {
            return _queue?.List(includeTerminal: false) ?? Array.Empty<IngestJob>();
        }
        catch
        {
            return Array.Empty<IngestJob>();
        }
    }

    /// <summary>How long a finished import stays on the queue card (so the "ready" state is visible).</summary>
    public static readonly TimeSpan FinishedJobVisibleFor = TimeSpan.FromMinutes(20);

    /// <summary>
    /// Jobs for the queue card: everything in flight, failed/expired ones (with the reason, until the user dismisses them)
    /// and imports that finished moments ago. Rejected jobs disappear.
    /// </summary>
    public IReadOnlyList<IngestJob> QueueJobs()
    {
        _ = DbRows();
        try
        {
            var cutoff = DateTimeOffset.UtcNow - FinishedJobVisibleFor;
            return _queue?.List(includeTerminal: true)
                       .Where(j => !JobStates.IsTerminal(j.State) ||
                                   j.State is JobStates.Failed or JobStates.Expired ||
                                   (j.State == JobStates.Cleaned && j.UpdatedUtc >= cutoff))
                       .ToList() ?? (IReadOnlyList<IngestJob>)Array.Empty<IngestJob>();
        }
        catch
        {
            return Array.Empty<IngestJob>();
        }
    }

    private IReadOnlyList<FeatureSessionSummaryDto> DbSummaries() =>
        DbRows().Select(r => new FeatureSessionSummaryDto(
                r.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                $"{r.MapName} {r.EndedUtc.ToLocalTime():yyyy-MM-dd HH:mm}",
                r.MapName,
                r.LocalPlayerName,
                r.SyncStatus == SyncStatuses.Ok,
                r.SyncStatus != SyncStatuses.Ok,
                "db",
                r.EndedUtc,
                r.Result,
                r.ScoreLocal,
                r.ScoreEnemy,
                r.Overall,
                r.SyncStatus,
                r.Archetype,
                r.Mode))
            .ToList();

    private FeatureBundle? DbBundle(string id)
    {
        var row = DbRows().FirstOrDefault(r => r.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) == id);
        var store = _store;
        if (row is null || store is null)
        {
            return null;
        }

        lock (_dbSync)
        {
            if (_dbBundles.TryGetValue(id, out var cached) && cached.Stamp == row.UpdatedUtc)
            {
                return cached;
            }
        }

        var featuresJson = store.GetDocument(row.Id, "features");
        if (featuresJson is null)
        {
            return null;
        }

        var features = JsonSerializer.Deserialize<Cs2FeaturesDocument>(featuresJson, JsonOptions);
        if (features is null)
        {
            return null;
        }

        ParsedDemoMinimalJson? parsed = null;
        if (store.GetDocument(row.Id, "demo_slim") is { } slim)
        {
            parsed = JsonSerializer.Deserialize<ParsedDemoMinimalJson>(slim, JsonOptions);
        }

        var bundle = new FeatureBundle(id, $"{row.MapName} {row.EndedUtc:yyyy-MM-dd HH:mm}", features, null, parsed, row.UpdatedUtc);
        lock (_dbSync)
        {
            _dbBundles[id] = bundle;
        }

        return bundle;
    }

    public IReadOnlyList<FeatureSessionSummaryDto> GetSummaries()
    {
        if (UsesDatabase)
        {
            return DbSummaries();
        }

        EnsureFresh();
        return _bundlesById.Values
            .Select(b => new FeatureSessionSummaryDto(
                b.Id,
                b.FileName,
                b.Features.MapName,
                b.Features.LocalPlayerName,
                b.Features.SyncPassed,
                b.Features.ExcludedFromRt,
                b.Features.SchemaVersion ?? "unknown"))
            .OrderBy(x => x.MapName)
            .ThenBy(x => x.FileName)
            .ToList();
    }

    /// <summary>
    /// Movement + mouse track for the round replay: the <c>replay</c> document in the match database, or the
    /// <c>cs2_series_*.csv</c> written next to the features JSON in folder mode. Null when neither exists.
    /// </summary>
    public ReplayTrack? GetReplayTrack(string id)
    {
        if (UsesDatabase)
        {
            var row = DbRows().FirstOrDefault(r => r.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) == id);
            var store = _store;
            return row is null || store is null ? null : ReplayTrack.FromJson(store.GetDocument(row.Id, ReplayTrack.DocumentKind));
        }

        var bundle = GetBundle(id);
        if (bundle is null || string.IsNullOrWhiteSpace(_featuresDirectory) || !Directory.Exists(_featuresDirectory))
        {
            return null;
        }

        const string prefix = "cs2_features_";
        var stem = Path.GetFileNameWithoutExtension(bundle.FileName);
        stem = stem.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? stem[prefix.Length..] : stem;
        var csv = Directory.EnumerateFiles(_featuresDirectory, $"cs2_series_{stem}.csv", SearchOption.AllDirectories).FirstOrDefault();
        return csv is null ? null : ReplayTrack.FromSeriesCsvFile(csv);
    }

    public FeatureBundle? GetBundle(string id)
    {
        if (UsesDatabase)
        {
            return DbBundle(id);
        }

        EnsureFresh();
        return _bundlesById.GetValueOrDefault(id);
    }

    private void EnsureFresh()
    {
        lock (_sync)
        {
            if (DateTime.UtcNow - _lastRefreshUtc < TimeSpan.FromSeconds(2))
            {
                return;
            }

            var result = new Dictionary<string, FeatureBundle>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(_featuresDirectory) && Directory.Exists(_featuresDirectory))
            {
                foreach (var file in Directory.GetFiles(_featuresDirectory, "cs2_features_*.json"))
                {
                    try
                    {
                        var id = Path.GetFileNameWithoutExtension(file);
                        var dir = Path.GetDirectoryName(file) ?? _featuresDirectory;
                        var stamp = Stamp(file, dir, _bundlesById.GetValueOrDefault(id)?.Features.DemoJsonPath);
                        if (_bundlesById.TryGetValue(id, out var cached) && cached.Stamp == stamp)
                        {
                            result[id] = cached;
                            continue;
                        }

                        var json = File.ReadAllText(file);
                        var features = JsonSerializer.Deserialize<Cs2FeaturesDocument>(json, JsonOptions);
                        if (features is null)
                        {
                            continue;
                        }

                        var fused = LoadFused(dir, features.DemoJsonPath);
                        var parsed = LoadParsed(features.DemoJsonPath);
                        result[id] = new FeatureBundle(id, Path.GetFileName(file), features, fused, parsed,
                            Stamp(file, dir, features.DemoJsonPath));
                    }
                    catch (Exception ex)
                    {
                        // Skip invalid file, but leave a trace so a missing session is explainable.
                        if (_warned.Add(file + "|" + File.GetLastWriteTimeUtc(file).Ticks))
                        {
                            _logger?.LogWarning(ex, "Pominięto nieczytelny plik cech {File}", file);
                        }
                    }
                }
            }

            _bundlesById = result;
            _lastRefreshUtc = DateTime.UtcNow;
        }
    }

    private static FusedDocumentJson? LoadFused(string directory, string? demoJsonPath)
    {
        var candidates = Directory.GetFiles(directory, "cs2_fused*.json");
        if (candidates.Length == 0)
        {
            return null;
        }

        var demoFile = string.IsNullOrWhiteSpace(demoJsonPath) ? null : Path.GetFileName(demoJsonPath);
        foreach (var path in candidates.OrderByDescending(File.GetLastWriteTimeUtc))
        {
            if (!string.IsNullOrWhiteSpace(demoFile))
            {
                try
                {
                    using var stream = File.OpenRead(path);
                    using var doc = JsonDocument.Parse(stream);
                    if (doc.RootElement.TryGetProperty("ParsedDemoJsonPath", out var parsedPath))
                    {
                        var value = parsedPath.GetString();
                        if (!string.IsNullOrWhiteSpace(value) &&
                            value.Contains(demoFile, StringComparison.OrdinalIgnoreCase))
                        {
                            return JsonSerializer.Deserialize<FusedDocumentJson>(File.ReadAllText(path), JsonOptions);
                        }
                    }
                }
                catch
                {
                    // Try next candidate.
                }
            }
        }

        try
        {
            var fallback = candidates.OrderByDescending(File.GetLastWriteTimeUtc).First();
            return JsonSerializer.Deserialize<FusedDocumentJson>(File.ReadAllText(fallback), JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Stream-deserializes only the blocks the dashboard needs; the huge state-sample array is skipped.</summary>
    private static ParsedDemoMinimalJson? LoadParsed(string? demoJsonPath)
    {
        if (string.IsNullOrWhiteSpace(demoJsonPath) || !File.Exists(demoJsonPath))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(demoJsonPath);
            return JsonSerializer.Deserialize<ParsedDemoMinimalJson>(stream, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static string Stamp(string featuresFile, string directory, string? demoJsonPath)
    {
        var parts = new List<string> { File.GetLastWriteTimeUtc(featuresFile).Ticks.ToString() };
        if (!string.IsNullOrWhiteSpace(demoJsonPath) && File.Exists(demoJsonPath))
        {
            parts.Add(File.GetLastWriteTimeUtc(demoJsonPath).Ticks.ToString());
        }

        var fused = Directory.GetFiles(directory, "cs2_fused*.json");
        parts.Add(fused.Length == 0 ? "0" : fused.Max(f => File.GetLastWriteTimeUtc(f).Ticks).ToString());
        return string.Join('|', parts);
    }

    internal sealed record FeatureBundle(
        string Id,
        string FileName,
        Cs2FeaturesDocument Features,
        FusedDocumentJson? Fused,
        ParsedDemoMinimalJson? Parsed,
        string Stamp);
}
