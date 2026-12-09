using AimDNA.Ingest;

namespace AimDNA.Starter.Tests;

public sealed class WeeklyReportTests
{
    // Stała strefa +01:00, żeby testy nie zależały od strefy komputera.
    private static readonly TimeZoneInfo Tz = TimeZoneInfo.CreateCustomTimeZone("test+1", TimeSpan.FromHours(1), "test+1", "test+1");

    // Poniedziałek 2026-11-30 00:00 +01:00 (tydzień ISO 49).
    private static readonly DateTimeOffset Week49 = new(2026, 11, 30, 0, 0, 0, TimeSpan.FromHours(1));

    private static WeeklyMatch M(
        string id,
        DateTimeOffset played,
        double? overall,
        string? archetype = "Entry",
        string result = "win",
        double? accuracy = null,
        double? rt = null,
        double? adr = null,
        double? cs = null)
    {
        var v = new Dictionary<string, double>();
        if (accuracy is { } a) v[MetricIds.Accuracy] = a;
        if (rt is { } r) v[MetricIds.MedianReactionTimeMs] = r;
        if (adr is { } d) v[MetricIds.Adr] = d;
        if (cs is { } c) v[MetricIds.CounterStrafeGoodRatio] = c;
        return new WeeklyMatch(id, played, "de_mirage", result, result == "win" ? 13 : 7, result == "win" ? 9 : 13, overall, archetype,
            new MatchMetricSnapshot(id, played, v, "de_mirage"));
    }

    [Fact]
    public void WeekStart_IsMondayMidnightLocal()
    {
        var sunday = new DateTimeOffset(2026, 12, 6, 23, 30, 0, TimeSpan.FromHours(1));
        Assert.Equal(Week49, WeeklyReports.WeekStart(sunday, Tz));
        // Niedziela 23:30 UTC to już poniedziałek 00:30 w +01:00 → następny tydzień.
        var sundayUtc = new DateTimeOffset(2026, 12, 6, 23, 30, 0, TimeSpan.Zero);
        Assert.Equal(Week49.AddDays(7), WeeklyReports.WeekStart(sundayUtc, Tz));
    }

    [Fact]
    public void Trends_CompareWithPreviousWeek_AndRespectDirection()
    {
        var matches = new[]
        {
            M("p1", Week49.AddDays(-5), 50, accuracy: 0.18, rt: 300),
            M("p2", Week49.AddDays(-4), 54, accuracy: 0.20, rt: 320),
            M("w1", Week49.AddDays(1), 60, accuracy: 0.24, rt: 360),
            M("w2", Week49.AddDays(2), 64, accuracy: 0.26, rt: 380),
        };

        var r = WeeklyReports.Build(matches, Week49, Tz);

        Assert.Equal(49, r.IsoWeek);
        Assert.Equal(2, r.Matches.Count);
        Assert.Equal(2, r.PreviousWeekMatches);

        var overall = r.Trends.Single(t => t.Definition.Id == WeeklyReports.Overall);
        Assert.Equal(62, overall.ThisWeek!.Value, 6);
        Assert.Equal(52, overall.Reference!.Value, 6);
        Assert.Equal(TrendDirection.Better, overall.Direction);
        Assert.Equal("poprzedni tydzień", overall.ComparedTo);

        // Czas reakcji rośnie → gorzej (mniej = lepiej).
        var rt = r.Trends.Single(t => t.Definition.Id == MetricIds.MedianReactionTimeMs);
        Assert.Equal(TrendDirection.Worse, rt.Direction);
        Assert.Contains(r.Headlines, h => h.StartsWith("Do poprawy: czas reakcji", StringComparison.Ordinal));

        var adr = r.Trends.Single(t => t.Definition.Id == MetricIds.Adr);
        Assert.Equal(TrendDirection.NoData, adr.Direction);
    }

    [Fact]
    public void Trends_FallBackToFourWeekBaseline_WhenPreviousWeekEmpty()
    {
        var matches = new[]
        {
            M("old", Week49.AddDays(-20), 40),
            M("w1", Week49.AddDays(1), 40.5),
        };

        var r = WeeklyReports.Build(matches, Week49, Tz);
        var overall = r.Trends.Single(t => t.Definition.Id == WeeklyReports.Overall);

        Assert.Equal(0, r.PreviousWeekMatches);
        Assert.StartsWith("średnia z 4", overall.ComparedTo);
        Assert.Equal(TrendDirection.Stable, overall.Direction);
    }

    [Fact]
    public void BestAndWorst_ByOverall_WithNotes()
    {
        var matches = new[]
        {
            M("a", Week49.AddDays(1), 55, adr: 70),
            M("b", Week49.AddDays(2), 78, adr: 110),
            M("c", Week49.AddDays(3), 41, result: "loss", adr: 52),
        };

        var r = WeeklyReports.Build(matches, Week49, Tz);

        Assert.Equal("b", r.Best!.Match.SessionId);
        Assert.Equal("c", r.Worst!.Match.SessionId);
        Assert.Equal("overall AimDNA", r.RankedBy);
        Assert.Contains(r.Best.Notes, n => n.StartsWith("ADR", StringComparison.Ordinal));
        Assert.Equal(2, r.Wins);
        Assert.Equal(1, r.Losses);
    }

    [Fact]
    public void SingleMatchWeek_HasBestButNoWorst()
    {
        var r = WeeklyReports.Build(new[] { M("a", Week49.AddDays(1), 60) }, Week49, Tz);
        Assert.NotNull(r.Best);
        Assert.Null(r.Worst);
    }

    [Fact]
    public void Archetype_ChangeDetectedAgainstMatchesBeforeWeek()
    {
        var matches = new[]
        {
            M("p1", Week49.AddDays(-3), 50, archetype: "Snajper"),
            M("p2", Week49.AddDays(-2), 50, archetype: "Snajper"),
            M("w1", Week49.AddDays(1), 50, archetype: "Entry"),
            M("w2", Week49.AddDays(2), 50, archetype: "Entry"),
            M("w3", Week49.AddDays(3), 50, archetype: "Snajper"),
        };

        var r = WeeklyReports.Build(matches, Week49, Tz);

        Assert.Equal("Entry", r.Archetype.Current);
        Assert.Equal("Snajper", r.Archetype.Previous);
        Assert.True(r.Archetype.Changed);
        Assert.Contains("Zmiana archetypu: Snajper → Entry.", r.Headlines);
    }

    [Fact]
    public void Goals_NewlyAchievedDuringWeek()
    {
        // Przed tygodniem: 1 z 3 meczów ≥ 60 % counter-strafe; w tygodniu 3 kolejne udane → 4 z 5.
        var matches = new List<WeeklyMatch>
        {
            M("p1", Week49.AddDays(-6), 50, cs: 0.40),
            M("p2", Week49.AddDays(-5), 50, cs: 0.65),
            M("w1", Week49.AddDays(1), 50, cs: 0.62),
            M("w2", Week49.AddDays(2), 50, cs: 0.70),
            M("w3", Week49.AddDays(3), 50, cs: 0.61),
        };

        var r = WeeklyReports.Build(matches, Week49, Tz);
        var g = r.Goals.Single(x => x.Goal.Id == "goal-counter-strafe");

        Assert.Equal(GoalChange.NewlyAchieved, g.Change);
        Assert.Equal(3, g.MatchesThisWeek);
        Assert.Equal(3, g.MetThisWeek);
        Assert.Equal(GoalChange.NewlyAchieved, r.Goals[0].Change);
        Assert.Contains(r.Headlines, h => h.StartsWith("Cel osiągnięty", StringComparison.Ordinal));
        // Cele bez danych w tym tygodniu nie są pokazywane.
        Assert.DoesNotContain(r.Goals, x => x.Goal.Id == "goal-adr");
    }

    [Fact]
    public void RecentWeeks_CoverEightWeeksEndingWithReportWeek()
    {
        var matches = new[] { M("old", Week49.AddDays(-14), 40), M("w1", Week49.AddDays(1), 60) };
        var r = WeeklyReports.Build(matches, Week49, Tz);

        Assert.Equal(8, r.RecentWeeks.Count);
        Assert.Equal(Week49, r.RecentWeeks[^1].WeekStart);
        Assert.Equal(1, r.RecentWeeks[^3].Matches);
        Assert.Equal(0, r.RecentWeeks[^2].Matches);
    }

    [Fact]
    public void ShortSummary_FitsBalloonAndMentionsCounts()
    {
        var matches = new[]
        {
            M("p1", Week49.AddDays(-3), 50, archetype: "Snajper"),
            M("w1", Week49.AddDays(1), 60, accuracy: 0.2),
            M("w2", Week49.AddDays(2), 70, result: "loss", accuracy: 0.3),
        };

        var text = WeeklyReports.ShortSummary(WeeklyReports.Build(matches, Week49, Tz));

        Assert.StartsWith("2 mecze (1W/1P).", text);
        Assert.Contains("Overall 50 → 65 ▲", text);
        Assert.True(text.Length <= 250);
        Assert.Equal("Brak meczów w tym tygodniu.", WeeklyReports.ShortSummary(WeeklyReports.Build(matches, Week49.AddDays(14), Tz)));
    }

    [Theory]
    [InlineData(1, "mecz")]
    [InlineData(3, "mecze")]
    [InlineData(5, "meczów")]
    [InlineData(12, "meczów")]
    [InlineData(22, "mecze")]
    public void MatchesWord_PolishPlural(int n, string expected) => Assert.Equal(expected, WeeklyReports.MatchesWord(n));

    [Fact]
    public void FromRow_MapsStoredMetrics()
    {
        var row = new MatchSummaryRow(7, "de_inferno", Week49.AddDays(1), 13, 10, "win", "me", "1", true, SyncStatuses.Ok, 66, "Entry", false, null, "");
        var m = WeeklyReportSource.FromRow(row, new Dictionary<string, double>
        {
            ["combat.accuracy"] = 0.21,
            ["rt.median_ms"] = 310,
            ["demo.adr"] = 88,
            ["demo.hs_percent"] = 45,
            ["demo.kills"] = 20,
            ["demo.deaths"] = 16,
        });

        Assert.Equal("7", m.SessionId);
        Assert.Equal(0.21, m.Value(MetricIds.Accuracy));
        Assert.Equal(0.45, m.Value(MetricIds.HeadshotKillShare)!.Value, 6);
        Assert.Equal(1.25, m.Value(MetricIds.KillDeathRatio)!.Value, 6);
        Assert.Equal(66, m.Value(WeeklyReports.Overall));
        Assert.Equal("13:10", m.ScoreText);
    }

    [Fact]
    public void TrayNotification_OncePerFinishedWeek_AndRespectsSwitch()
    {
        var lastWeek = Week49;
        Assert.True(IngestCoordinator.ShouldNotify(new WeeklyReportState(), lastWeek));
        Assert.True(IngestCoordinator.ShouldNotify(new WeeklyReportState(true, new DateOnly(2026, 11, 23)), lastWeek));
        Assert.False(IngestCoordinator.ShouldNotify(new WeeklyReportState(true, new DateOnly(2026, 11, 30)), lastWeek));
        Assert.False(IngestCoordinator.ShouldNotify(new WeeklyReportState(false, null), lastWeek));
    }
}
