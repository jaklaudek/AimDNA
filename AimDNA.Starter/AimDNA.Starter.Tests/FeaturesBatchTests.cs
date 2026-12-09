using System.Text.Json;

namespace AimDNA.Starter.Tests;

public sealed class FeaturesBatchTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mysz-batch-test-" + Guid.NewGuid().ToString("N"));

    public FeaturesBatchTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Manifest_relative_paths_resolve_against_its_folder()
    {
        var m = new PairManifest
        {
            SessionId = Guid.NewGuid(),
            MouseLogPath = "logs/mouse_log.mll.gz",
            KeyboardLogPath = Path.Combine(_dir, "abs.csv.gz"),
            ParsedDemoJsonPath = "parsed.json",
            ParticipantId = "P01"
        };

        var r = m.WithPathsRelativeTo(_dir);

        Assert.Equal(Path.Combine(_dir, "logs", "mouse_log.mll.gz"), r.MouseLogPath);
        Assert.Equal(Path.Combine(_dir, "abs.csv.gz"), r.KeyboardLogPath);
        Assert.Equal(Path.Combine(_dir, "parsed.json"), r.ParsedDemoJsonPath);
        Assert.Null(r.DemoPath);
        Assert.Equal(("P01", m.SessionId), (r.ParticipantId, r.SessionId));
    }

    [Fact]
    public async Task Batch_finds_only_pair_manifests_and_reports_failures_as_rows()
    {
        await new PairManifest { SessionId = Guid.NewGuid(), MouseLogPath = "missing.mll.gz", ParsedDemoJsonPath = "missing.json", ParticipantId = "P07" }
            .SaveAsync(Path.Combine(_dir, "b_pair.json"));
        await File.WriteAllTextAsync(Path.Combine(_dir, "a_config.json"), JsonSerializer.Serialize(FeatureConfig.Default));
        await File.WriteAllTextAsync(Path.Combine(_dir, "c_broken.json"), "{ not json");

        var manifests = FeaturesBatch.FindManifests(_dir);
        Assert.Equal(new[] { Path.Combine(_dir, "b_pair.json") }, manifests);

        var outDir = Path.Combine(_dir, "out");
        var items = await FeaturesBatch.RunAsync(manifests, outDir, FeatureConfig.Default, false, true, null);

        var item = Assert.Single(items);
        Assert.Equal("error", item.Status);
        Assert.Contains("Mouse log missing", item.Error);
        var csv = await File.ReadAllLinesAsync(Path.Combine(outDir, FeaturesBatch.SummaryCsvName));
        Assert.Equal(2, csv.Length);
        var header = csv[0].Split(',');
        Assert.Equal(FeaturesBatch.Columns.Length, header.Length);
        Assert.StartsWith("P07,", csv[1]);
        Assert.Contains(",b_pair,error,", csv[1]);
        Assert.True(File.Exists(Path.Combine(outDir, FeaturesBatch.BatchJsonName)));
    }

    [Fact]
    public void Summary_row_reads_report_fields_and_quotes_cells()
    {
        var (mouse, frames) = MatchFixture.RotatingPlayer(640, ms => ms < 300 ? 3 : 0);
        var inputs = MatchFixture.Inputs(MatchFixture.Demo(frames, 640), mouse);
        var report = FeaturesPipeline.Compute(inputs, FeatureConfig.Default, null, null);
        var item = new FeaturesBatchItem("x.json", "pair,1", "ok", "f.json", null, report, null);

        var lines = FeaturesBatch.SummaryCsv(new[] { item }).TrimEnd().Split(Environment.NewLine);

        var header = lines[0].Split(',');
        Assert.Contains("\"pair,1\"", lines[1]);
        var cells = lines[1].Replace("\"pair,1\"", "pair1").Split(',');
        Assert.Equal(header.Length, cells.Length);
        Assert.Equal("1", cells[Array.IndexOf(header, "SyncPassed")]);
        Assert.Contains("no_pair_manifest", cells[Array.IndexOf(header, "QualityFlags")]);
    }

    [Fact]
    public void Failed_sync_keeps_demo_features_and_nulls_input_features()
    {
        var (mouse, frames) = MatchFixture.RotatingPlayer(640, ms => ms < 300 ? 3 : 0);
        var inputs = MatchFixture.Inputs(MatchFixture.Demo(frames, 640), mouse, syncPassed: false);

        var report = FeaturesPipeline.Compute(inputs, FeatureConfig.Default, null, null);

        Assert.Null(report.ViewValidation);
        Assert.Null(report.Jitter);
        Assert.Null(report.Overshoot);
        Assert.Null(report.InputActivity);
        Assert.NotNull(report.Combat);
        Assert.NotNull(report.Economy);
        Assert.NotNull(report.FovOnsetSummary);
        Assert.Contains("sync_failed_mouse_features_null", report.QualityFlags);
        Assert.Contains("fov_view_demo_only", report.QualityFlags);
    }

    [Fact]
    public void Feature_report_is_deterministic()
    {
        string Run()
        {
            var (mouse, frames) = MatchFixture.RotatingPlayer(1280, ms => ms % 400 < 40 ? 20 : 0);
            var inputs = MatchFixture.Inputs(MatchFixture.Demo(frames, 1280), mouse);
            return JsonSerializer.Serialize(FeaturesPipeline.Compute(inputs, FeatureConfig.Default, null, null), FeaturesPipeline.JsonOptions);
        }

        Assert.Equal(Run(), Run());
    }
}
