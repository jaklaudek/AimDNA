namespace AimDNA.Starter.Web;

internal sealed class BlazorDashboardService
{
    private readonly ReportCatalogService _catalog;

    public BlazorDashboardService(ReportCatalogService catalog)
    {
        _catalog = catalog;
    }

    public IReadOnlyList<ReportSummaryDto> GetReports() => _catalog.GetSummaries();

    public BehavioralProfilingReport? GetReport(string reportId) => _catalog.GetReport(reportId);

    public object? GetProfile(string reportId)
    {
        var report = _catalog.GetReport(reportId);
        if (report is null)
        {
            return null;
        }

        return new
        {
            report.Score,
            report.DemoAggregate,
            report.Sync,
            report.Source
        };
    }

    public IReadOnlyList<dynamic> GetScoreboard(string reportId)
    {
        var parsed = _catalog.GetParsedDemo(reportId);
        if (parsed is null)
        {
            return Array.Empty<dynamic>();
        }

        return (parsed.BehavioralProfiles ?? new List<Cs2BehavioralProfileDemoDto>())
            .Select(x => (dynamic)new
            {
                x.PlayerName,
                x.Team,
                x.Kills,
                x.Deaths,
                x.Adr,
                x.HeadshotPercent,
                UtilityDamage = x.HeGrenadeDamage,
                x.EntryIndexPercent,
                ClutchWinRate = 0d
            })
            .OrderByDescending(x => x.Adr)
            .ToList();
    }
}
