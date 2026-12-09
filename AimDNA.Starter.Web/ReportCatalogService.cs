using System.Text.Json;

namespace AimDNA.Starter.Web;

internal sealed class ReportCatalogService
{
    private readonly string _reportsDirectory;
    private readonly object _sync = new();
    private DateTime _lastRefreshUtc = DateTime.MinValue;
    private Dictionary<string, BehavioralProfilingReport> _reportsById = new(StringComparer.OrdinalIgnoreCase);

    private readonly ILogger<ReportCatalogService>? _logger;
    // Directory is rescanned every few seconds; warn once per file version, not on every refresh.
    private readonly HashSet<string> _warned = new(StringComparer.OrdinalIgnoreCase);

    public ReportCatalogService(IConfiguration configuration, ILogger<ReportCatalogService>? logger = null)
    {
        _logger = logger;
        _reportsDirectory = configuration["ReportsDirectory"] ?? string.Empty;
    }

    public IReadOnlyList<ReportSummaryDto> GetSummaries()
    {
        EnsureFresh();
        return _reportsById
            .Select(kvp => ToSummary(kvp.Key, kvp.Value))
            .OrderByDescending(x => x.GeneratedAtUtc)
            .ToList();
    }

    public BehavioralProfilingReport? ResolveReport(string? reportId)
    {
        EnsureFresh();
        if (!string.IsNullOrWhiteSpace(reportId) && _reportsById.TryGetValue(reportId, out var report))
        {
            return report;
        }

        return _reportsById
            .OrderByDescending(x => x.Value.GeneratedAtUtc)
            .Select(x => x.Value)
            .FirstOrDefault();
    }

    public BehavioralProfilingReport? GetReport(string reportId)
    {
        EnsureFresh();
        return _reportsById.GetValueOrDefault(reportId);
    }

    public ParsedDemoDto? GetParsedDemo(string reportId)
    {
        var report = GetReport(reportId);
        if (report is null || string.IsNullOrWhiteSpace(report.Source.ParsedDemoJsonPath))
        {
            return null;
        }

        if (!File.Exists(report.Source.ParsedDemoJsonPath))
        {
            return null;
        }

        var json = File.ReadAllText(report.Source.ParsedDemoJsonPath);
        return JsonSerializer.Deserialize<ParsedDemoDto>(json);
    }

    private void EnsureFresh()
    {
        lock (_sync)
        {
            if (DateTime.UtcNow - _lastRefreshUtc < TimeSpan.FromSeconds(2))
            {
                return;
            }

            var result = new Dictionary<string, BehavioralProfilingReport>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(_reportsDirectory))
            {
                var files = Directory.GetFiles(_reportsDirectory, "behavioral_profile*.json");
                foreach (var file in files)
                {
                    try
                    {
                        var json = File.ReadAllText(file);
                        var report = JsonSerializer.Deserialize<BehavioralProfilingReport>(json);
                        if (report is null)
                        {
                            continue;
                        }

                        var id = Path.GetFileNameWithoutExtension(file);
                        result[id] = report;
                    }
                    catch (Exception ex)
                    {
                        // Skip invalid file, but leave a trace so an empty report list is explainable.
                        if (_warned.Add(file + "|" + File.GetLastWriteTimeUtc(file).Ticks))
                        {
                            _logger?.LogWarning(ex, "Pominięto nieczytelny raport {File}", file);
                        }
                    }
                }
            }

            _reportsById = result;
            _lastRefreshUtc = DateTime.UtcNow;
        }
    }

    private static ReportSummaryDto ToSummary(string id, BehavioralProfilingReport report)
    {
        return new ReportSummaryDto(
            Id: id,
            GeneratedAtUtc: report.GeneratedAtUtc,
            MapName: report.Source.MapName,
            Archetype: report.Score.Archetyp,
            MatchCoveragePercent: report.Sync.MatchCoveragePercent);
    }
}
