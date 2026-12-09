using System.Text.Json;
using AimDNA.Ingest;

namespace AimDNA.Starter;

/// <summary>
/// Raport tygodniowy w trayu: krótkie podsumowanie w menu i jedno powiadomienie na tydzień
/// o zakończonym tygodniu. Liczy go <see cref="WeeklyReports"/> z Ingest.Core — tym samym algorytmem co strona /raport.
/// Tray czyta metryki z <c>metric_values</c>, więc część metryk (np. counter-strafe) widać tylko w panelu.
/// </summary>
internal sealed partial class IngestCoordinator
{
    /// <summary>Ile po starcie loggera czekamy z powiadomieniem, żeby nie nakładało się na dymek startowy.</summary>
    private static readonly TimeSpan WeeklyNotifyStartDelay = TimeSpan.FromMinutes(1);

    private readonly DateTimeOffset _createdUtc = DateTimeOffset.UtcNow;
    private WeeklyReportState? _weeklyState;

    /// <summary>Raport dla tygodnia zawierającego <paramref name="day"/> (null = bieżący, a gdy pusty — poprzedni).</summary>
    public WeeklyReport? BuildWeeklyReport(DateTimeOffset? day = null)
    {
        try
        {
            EnsureDb(_settingsStore.Load().EffectiveIngest);
            var now = DateTimeOffset.Now;
            var current = WeeklyReports.WeekStart(day ?? now);
            // 10 tygodni wstecz wystarcza na tydzień poprzedni, średnią z 4 tygodni i wykres 8 tygodni.
            var matches = WeeklyReportSource.FromStore(_store!, current.AddDays(-7 * 10));
            if (day is null && !matches.Any(m => m.PlayedUtc >= current))
            {
                current = WeeklyReports.PreviousWeekStart(current);
            }

            return WeeklyReports.Build(matches, current);
        }
        catch (Exception ex)
        {
            Log("Raport tygodniowy: " + ex.Message);
            return null;
        }
    }

    public string WeeklyReportTitle(WeeklyReport r) =>
        $"{AppBranding.Name} - tydzień {r.IsoWeek} ({r.WeekStart.ToLocalTime():d.MM}–{r.WeekEnd.ToLocalTime().AddDays(-1):d.MM})";

    public void ShowWeeklyReportBalloon()
    {
        if (BuildWeeklyReport() is not { } r)
        {
            return;
        }

        var ingest = _settingsStore.Load().EffectiveIngest;
        Balloon(WeeklyReportTitle(r), WeeklyReports.ShortSummary(r) + " Kliknij, aby otworzyć raport.", ToolTipIcon.Info,
            () => OpenUrl(WeeklyReportUrl(ingest, r.WeekStart), ingest));
    }

    public void OpenWeeklyReport(DateTimeOffset? weekStart = null)
    {
        var ingest = _settingsStore.Load().EffectiveIngest;
        OpenUrl(WeeklyReportUrl(ingest, weekStart), ingest);
    }

    internal static string WeeklyReportUrl(IngestSettings ingest, DateTimeOffset? weekStart) =>
        ingest.DashboardUrl.TrimEnd('/') + "/raport" +
        (weekStart is { } w ? "?tydzien=" + w.ToLocalTime().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : "");

    public bool WeeklyNotificationsEnabled
    {
        get => LoadWeeklyState().Enabled;
        set => SaveWeeklyState(LoadWeeklyState() with { Enabled = value });
    }

    /// <summary>
    /// Raz w tygodniu, przy pierwszym ticku w nowym tygodniu (poza meczem i gdy CS2 nie działa), pokazuje podsumowanie
    /// zakończonego tygodnia — o ile był w nim choć jeden mecz.
    /// </summary>
    private void MaybeNotifyWeeklyReport(DateTimeOffset nowUtc, bool cs2Running)
    {
        if (cs2Running || nowUtc - _createdUtc < WeeklyNotifyStartDelay)
        {
            return;
        }

        var state = LoadWeeklyState();
        var thisWeek = WeeklyReports.WeekStart(nowUtc);
        var lastWeek = WeeklyReports.PreviousWeekStart(thisWeek);
        if (!ShouldNotify(state, lastWeek))
        {
            return;
        }

        // Zapisujemy przed pokazaniem: bez meczów albo przy błędzie też nie pytamy co 15 s.
        SaveWeeklyState(state with { LastNotifiedWeek = DateOnly.FromDateTime(lastWeek.DateTime) });
        if (BuildWeeklyReport(lastWeek) is not { Matches.Count: > 0 } r)
        {
            return;
        }

        var ingest = _settingsStore.Load().EffectiveIngest;
        Balloon(WeeklyReportTitle(r), WeeklyReports.ShortSummary(r) + " Kliknij, aby otworzyć raport.", ToolTipIcon.Info,
            () => OpenUrl(WeeklyReportUrl(ingest, r.WeekStart), ingest));
        Log($"Raport tygodniowy: powiadomienie za tydzień {r.IsoWeek} ({r.Matches.Count} meczów).");
    }

    internal static bool ShouldNotify(WeeklyReportState state, DateTimeOffset lastWeekStart) =>
        state.Enabled && (state.LastNotifiedWeek is not { } done || done < DateOnly.FromDateTime(lastWeekStart.DateTime));

    private static string WeeklyStatePath() => AimDNA.Ingest.AppDataPaths.File("weekly-report.json");

    private WeeklyReportState LoadWeeklyState()
    {
        if (_weeklyState is not null)
        {
            return _weeklyState;
        }

        try
        {
            var path = WeeklyStatePath();
            _weeklyState = File.Exists(path)
                ? JsonSerializer.Deserialize<WeeklyReportState>(File.ReadAllText(path)) ?? new WeeklyReportState()
                : new WeeklyReportState();
        }
        catch
        {
            _weeklyState = new WeeklyReportState();
        }

        return _weeklyState;
    }

    private void SaveWeeklyState(WeeklyReportState state)
    {
        _weeklyState = state;
        try
        {
            var path = WeeklyStatePath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(state));
        }
        catch (Exception ex)
        {
            Log("Raport tygodniowy (zapis stanu): " + ex.Message);
        }
    }
}

/// <param name="Enabled">Czy pokazywać cotygodniowe powiadomienie (przełącznik w menu traya).</param>
/// <param name="LastNotifiedWeek">Poniedziałek tygodnia, o którym już powiadomiono.</param>
internal sealed record WeeklyReportState(bool Enabled = true, DateOnly? LastNotifiedWeek = null);
