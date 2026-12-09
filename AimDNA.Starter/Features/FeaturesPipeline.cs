using System.Text.Json;
using System.Text.Json.Serialization;
using AimDNA.Ingest;

namespace AimDNA.Starter;

/// <summary>
/// Milestone B: integrity → parse → fuse/sync → RT (ReactionTimePipeline) → per-tick series → features → JSON.
/// Output is deterministic for the same inputs (no timestamps in the features document).
/// </summary>
internal sealed class FeaturesPipeline
{
    public const string SchemaVersion = "features-v1";

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    public async Task<FeaturesPipelineOutput> RunAsync(
        ReactionTimePipelineRequest request,
        FeatureConfig config,
        bool writeSeriesCsv,
        CancellationToken cancellationToken = default)
    {
        config.Validate();
        var rt = await new ReactionTimePipeline().RunAsync(request, cancellationToken);
        var fused = JsonSerializer.Deserialize<Cs2FusionResult>(await File.ReadAllTextAsync(rt.FusedJsonPath, cancellationToken))
                    ?? throw new InvalidOperationException("Could not reload fused JSON.");
        var inputs = MatchInputs.Load(fused, request.Manifest, config.Scope);
        var report = Compute(inputs, config, rt.Report, request.Manifest);

        var stem = Path.GetFileNameWithoutExtension(fused.ParsedDemoJsonPath);
        var featuresPath = Path.Combine(request.OutputDirectory, $"cs2_features_{stem}.json");
        await File.WriteAllTextAsync(featuresPath, JsonSerializer.Serialize(report, JsonOptions), cancellationToken);

        string? seriesPath = null;
        if (writeSeriesCsv)
        {
            seriesPath = Path.Combine(request.OutputDirectory, $"cs2_series_{stem}.csv");
            TickTimeSeries.Build(inputs).WriteCsv(seriesPath);
        }

        return new FeaturesPipelineOutput(featuresPath, seriesPath, rt.ReactionTimeReportPath, report);
    }

    internal static MatchFeaturesReport Compute(
        MatchInputs inputs,
        FeatureConfig config,
        ReactionTimeMatchReport? rtReport,
        PairManifest? manifest)
    {
        var flags = new List<string>();
        var syncOk = inputs.Fused.SyncPassed && !inputs.Fused.ExcludedFromRt;
        if (!syncOk)
        {
            flags.Add("sync_failed_mouse_features_null");
        }

        if (manifest is null)
        {
            flags.Add("no_pair_manifest");
        }

        if (inputs.Cvars is null)
        {
            flags.Add("no_game_cvars");
        }

        if (inputs.DisplaySource == "default")
        {
            flags.Add("display_profile_default");
        }

        if (inputs.Keyboard.Count == 0)
        {
            flags.Add("no_keyboard_log");
        }

        var series = TickTimeSeries.Build(inputs);
        ViewAngleValidationReport? view = null;
        FovOnsetResult? fov = null;
        if (syncOk)
        {
            view = ViewAngleValidation.Run(inputs, config.ViewValidation);
            if (!view.Passed)
            {
                flags.Add("view_validation_failed");
            }

            fov = FovOnsetDetector.Detect(inputs, config.EyeHeight);
        }
        else
        {
            fov = FovOnsetDetector.Detect(inputs.WithoutInputLogs(), config.EyeHeight);
            flags.Add("fov_view_demo_only");
        }

        var combat = CombatFeatures.Compute(inputs, config, fov);

        JitterFeatures? jitter = null;
        OvershootFeatures? overshoot = null;
        var reportGapMs = FeaturesPipelineMath.MedianReportGapMs(inputs);
        if (reportGapMs > 2d)
        {
            flags.Add("mouse_report_rate_below_1khz");
        }

        if (syncOk && inputs.Cvars is not null)
        {
            var viewModel = new ViewModel(inputs, series);
            jitter = PsychomotorFeatures.Jitter(inputs, viewModel, config.Jitter);
            overshoot = PsychomotorFeatures.Overshoot(inputs, viewModel, config.Overshoot, config.EyeHeight);
        }

        InputActivityFeatures? activity = null;
        if (syncOk)
        {
            activity = InputActivity.Compute(inputs, config.InputActivity, CombatFeatures.EngagementOpenings(fov.Onsets, inputs, config.Rt));
        }

        var economy = EconomyCalculator.Compute(inputs, config.Economy);
        var role = RoleFeatureCalculator.Compute(inputs);
        if (role is null)
        {
            flags.Add("no_role_features");
        }

        if (inputs.Demo.EconomySnapshots is not { Count: > 0 })
        {
            flags.Add("no_freeze_end_ticks");
        }

        var analysis = AdvancedAnalysisCalculator.Compute(inputs, config, syncOk, fov, overshoot, economy, rtReport?.ReactionTime, combat);

        var partial = new MatchFeaturesReport
        {
            SchemaVersion = SchemaVersion,
            ConfigSchemaVersion = config.SchemaVersion,
            ParticipantId = manifest?.ParticipantId,
            SessionId = manifest?.SessionId,
            DemoJsonPath = inputs.Fused.ParsedDemoJsonPath,
            MouseLogPath = inputs.Fused.MouseLogPath,
            KeyboardLogPath = inputs.Fused.KeyboardLogPath,
            MapName = inputs.Fused.MapName,
            LocalPlayerName = inputs.Local.Name,
            LocalPlayerSteamId = inputs.Local.SteamId,
            LocalPlayerUserId = inputs.Local.UserId,
            SyncPassed = inputs.Fused.SyncPassed,
            ExcludedFromRt = inputs.Fused.ExcludedFromRt,
            SyncReport = inputs.Fused.SyncReport,
            Display = inputs.Display,
            DisplaySource = inputs.DisplaySource,
            Cvars = inputs.Cvars,
            LiveWindowStartTick = inputs.LiveWindow.StartTick,
            LiveWindowEndTick = inputs.LiveWindow.EndTick,
            TickRate = inputs.TickRate,
            Series = series.Summary,
            ViewValidation = view,
            ReactionTime = rtReport?.ReactionTime,
            ReactionTimeHasSpottedOnly = rtReport?.ReactionTimeHasSpottedOnly,
            FovOnsetSummary = fov?.Comparison,
            FovOnsets = fov?.Onsets,
            MedianMouseReportGapMs = reportGapMs is null ? null : Math.Round(reportGapMs.Value, 3),
            Jitter = jitter,
            Overshoot = overshoot,
            Combat = combat,
            InputActivity = activity,
            Economy = economy,
            Role = role,
            Analysis = analysis,
            QualityFlags = flags,
            LimitationsNote =
                "Demo player state is sampled every 4 ticks (62.5 ms); values between frames are interpolated. " +
                "Mouse-derived features require a passed sync and GameCvars; otherwise they are null.",
            Profile = null
        };

        var profiled = partial with { Profile = PlayerProfileScorer.Score(partial, config) };
        var adr = ResolveAdr(profiled);
        var hltv = role is null
            ? null
            : HltvRating.Compute(
                role.Rounds,
                role.Kills,
                role.Deaths,
                role.Assists,
                adr ?? 0d,
                role.KastRate,
                role.Opening.OpeningKills,
                role.Opening.OpeningDeaths,
                role.Clutch.Wins,
                role.Clutch.ClutchKills);
        var tips = TrainingRecommendations.Evaluate(TrainingRecommendationsMapping.FromReport(profiled, adr));
        return profiled with { HltvRating = hltv, TrainingRecommendations = tips };
    }

    private static double? ResolveAdr(MatchFeaturesReport report)
    {
        var rounds = report.Role?.Rounds
            ?? report.Economy?.RoundsWithEconomy
            ?? report.Combat?.ByRound?.Count
            ?? 0;
        if (report.Combat?.Overall is { } overall && rounds > 0)
        {
            return Math.Round(overall.Damage / (double)rounds, 3);
        }

        return null;
    }
}

internal static partial class FeaturesPipelineMath
{
    internal static double? MedianReportGapMs(MatchInputs inputs)
    {
        var gaps = new List<double>();
        for (var i = 1; i < inputs.Mouse.Count; i++)
        {
            var g = inputs.Mouse[i].TimeMs - inputs.Mouse[i - 1].TimeMs;
            if (g > 0 && g < 50)
            {
                gaps.Add(g);
            }
        }

        return PsychomotorFeatures.Median(gaps);
    }
}

internal sealed record FeaturesPipelineOutput(
    string FeaturesPath,
    string? SeriesCsvPath,
    string ReactionTimeReportPath,
    MatchFeaturesReport Report);

internal sealed record MatchFeaturesReport
{
    public required string SchemaVersion { get; init; }
    public required string ConfigSchemaVersion { get; init; }
    public string? ParticipantId { get; init; }
    public Guid? SessionId { get; init; }
    public required string DemoJsonPath { get; init; }
    public required string MouseLogPath { get; init; }
    public string? KeyboardLogPath { get; init; }
    public string? MapName { get; init; }
    public string? LocalPlayerName { get; init; }
    public ulong? LocalPlayerSteamId { get; init; }
    public int? LocalPlayerUserId { get; init; }
    public bool SyncPassed { get; init; }
    public bool ExcludedFromRt { get; init; }
    public SyncQualityReport? SyncReport { get; init; }
    public required DisplayProfile Display { get; init; }
    public required string DisplaySource { get; init; }
    public MouseCvars? Cvars { get; init; }
    public int LiveWindowStartTick { get; init; }
    public int LiveWindowEndTick { get; init; }
    public double TickRate { get; init; }
    public required TickSeriesSummary Series { get; init; }
    public ViewAngleValidationReport? ViewValidation { get; init; }
    /// <summary>RT v2-FOV (one sample per engagement); null when sync failed.</summary>
    public ReactionTimeResult? ReactionTime { get; init; }
    public ReactionTimeResult? ReactionTimeHasSpottedOnly { get; init; }
    public FovOnsetComparison? FovOnsetSummary { get; init; }
    public IReadOnlyList<FovOnset>? FovOnsets { get; init; }
    /// <summary>Median gap between consecutive mouse reports while moving (gaps &lt; 50 ms); ≈ 1 ms on the 1 kHz logger.</summary>
    public double? MedianMouseReportGapMs { get; init; }
    public JitterFeatures? Jitter { get; init; }
    public OvershootFeatures? Overshoot { get; init; }
    public CombatFeatureSet? Combat { get; init; }
    /// <summary>APM, key dwell/flight; null when sync failed (log events cannot be placed on the demo axis).</summary>
    public InputActivityFeatures? InputActivity { get; init; }
    public EconomyFeatures? Economy { get; init; }
    /// <summary>Opening duels, trades, clutches, utility, weapon mix and positioning (demo-only, no sync needed).</summary>
    public RoleFeatures? Role { get; init; }
    /// <summary>Spray/recoil, crosshair placement quality, flick over/undershoot + sensitivity hint, results by round context.</summary>
    public AdvancedAnalysis? Analysis { get; init; }
    public MatchPlayerProfile? Profile { get; init; }
    /// <summary>HLTV Rating 2.0 breakdown for the local player (Floppy/hltv-rating coefficients).</summary>
    public HltvRatingBreakdown? HltvRating { get; init; }
    /// <summary>3–7 actionable training insights (Polish) from Profile + Role + combat/psychomotor.</summary>
    public IReadOnlyList<TrainingInsight>? TrainingRecommendations { get; init; }
    public required IReadOnlyList<string> QualityFlags { get; init; }
    public required string LimitationsNote { get; init; }
}
