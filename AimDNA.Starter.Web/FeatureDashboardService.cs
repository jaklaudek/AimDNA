using AimDNA.Ingest;
using AimDNA.Starter;

namespace AimDNA.Starter.Web;

internal sealed class FeatureDashboardService
{
    private readonly FeaturesCatalogService _catalog;
    private readonly SkinMetaCache _skins;

    public FeatureDashboardService(FeaturesCatalogService catalog, SkinMetaCache skins)
    {
        _catalog = catalog;
        _skins = skins;
    }

    public IReadOnlyList<FeatureSessionSummaryDto> GetSessions() => _catalog.GetSummaries();

    /// <summary>Match mode label (wingman / competitive / …) from DB summary or slim demo JSON.</summary>
    public string? GetGameMode(string sessionId)
    {
        var summary = _catalog.GetSummaries().FirstOrDefault(s => s.Id == sessionId);
        if (!string.IsNullOrWhiteSpace(summary?.Mode))
        {
            return summary!.Mode;
        }

        return _catalog.GetBundle(sessionId)?.Parsed?.GameModeLabel;
    }

    /// <summary>
    /// The dashboard's own player's crosshair, read from their local CS2 config at log time — null when
    /// the session predates crosshair capture, or has no usable cvars at all (e.g. demo-only import).
    /// </summary>
    public CrosshairViewDto? GetCrosshair(string sessionId)
    {
        var crosshair = _catalog.GetBundle(sessionId)?.Features.Cvars?.Crosshair;
        return crosshair is null ? null : CrosshairCommands.FromJson(crosshair);
    }

    /// <summary>Backlog 4: fatigue table (halves, overtime, after long rounds); null for matches analysed before analysis-v2.</summary>
    public FatigueViewDto? GetFatigue(string sessionId) =>
        FatigueView.Build(_catalog.GetBundle(sessionId)?.Features.Analysis?.Fatigue);

    public SyncReportViewDto? GetSyncReport(string sessionId)
    {
        var bundle = _catalog.GetBundle(sessionId);
        var report = bundle?.Features.SyncReport;
        if (bundle is null || report is null)
        {
            return null;
        }

        return new SyncReportViewDto(
            report.SyncPassed,
            report.ExcludedFromRt,
            report.MatchedPairCount,
            report.MedianAbsResidualMs,
            report.P95AbsResidualMs,
            report.DriftMsPerMatch,
            report.MinMatchedPairsRequired,
            report.MedianAbsResidualMaxMs,
            report.P95AbsResidualMaxMs,
            report.DriftMaxMsPerMatch,
            report.CalibrationWeapon,
            report.OffsetRefinementMs,
            report.FailureReason,
            BuildGates(report));
    }

    public ProfileRadarDto? GetProfileRadar(string sessionId)
    {
        var bundle = _catalog.GetBundle(sessionId);
        if (bundle is null || bundle.Features.SchemaVersion == FeaturesSummary.DemoOnlySchema)
        {
            return null;
        }

        var profile = bundle.Features.Profile;
        if (profile?.Dimensions is not null)
        {
            var d = profile.Dimensions;
            var axes = new List<RadarAxisDto>
            {
                Axis(profile, "Psychomotor", "Psychomotoryka", "Psychom.", d.Psychomotor),
                Axis(profile, "Tactical", "Taktyka", "Taktyka", d.Tactical),
                Axis(profile, "Combat", "Walka", "Walka", d.Combat),
                Axis(profile, "StressTilt", "Stres / tilt", "Stres", d.StressTilt),
                Axis(profile, "Strategic", "Strategia", "Strat.", d.Strategic)
            };

            return new ProfileRadarDto(
                axes,
                Math.Round(profile.Overall, 1),
                Math.Round(profile.TiltMeter, 1),
                profile.Archetype ?? "—",
                "Pięć wymiarów, każdy złożony z ważonych składowych. Najedź na słupek, kartę lub oś radaru, aby zobaczyć rozbicie.",
                FromMilestoneC: true,
                Archetypes: profile.Archetypes?.Primary is null ? null : profile.Archetypes);
        }

        return BuildLegacyPlaceholderRadar(bundle.Features);
    }

    private static RadarAxisDto Axis(ProfileBlockJson profile, string dimension, string label, string shortLabel, double value)
    {
        var components = profile.Breakdown?
            .FirstOrDefault(b => string.Equals(b.Dimension, dimension, StringComparison.Ordinal))?.Components?
            .Select(c => new ProfileComponentDto(
                c.Metric ?? "",
                c.Label ?? c.Metric ?? "",
                c.Unit ?? "",
                c.RawValue,
                c.NormalizedScore,
                c.Weight,
                c.EffectiveWeight,
                c.Contribution,
                c.Missing,
                c.Direction ?? "",
                c.PoorAnchor,
                c.ExcellentAnchor,
                c.Source ?? ""))
            .ToList();
        return new RadarAxisDto(label, Math.Round(value, 1), $"Profile.Dimensions.{dimension}", shortLabel, components);
    }

    public CombatSummaryDto? GetCombatSummary(string sessionId)
    {
        var bundle = _catalog.GetBundle(sessionId);
        if (bundle is null)
        {
            return null;
        }

        var c = bundle.Features.Combat;
        var rt = bundle.Features.ReactionTime;
        var j = bundle.Features.Jitter;
        return new CombatSummaryDto(
            c?.Overall?.Shots,
            c?.Overall?.Hits,
            c?.Overall?.Accuracy,
            c?.Overall?.HeadshotHitShare,
            c?.Overall?.Kills,
            rt?.MedianAcceptedReactionTimeMs,
            rt?.AcceptedCount,
            c?.CounterStrafe?.CounterStrafeRate,
            c?.CrosshairPlacement?.MedianAngleDeg ?? c?.CrosshairPlacement?.MedianOffsetDeg,
            c?.CrosshairPlacement?.ShareWithin5Deg,
            j?.StressToCalmRmsRatio,
            c?.CounterStrafe?.LeetifyStyle?.GoodRatio,
            c?.CounterStrafe?.LeetifyStyle?.GoodShots,
            c?.CounterStrafe?.LeetifyStyle?.EligibleShots,
            c?.CounterStrafe?.LeetifyStyle?.AccurateRatio,
            c?.CounterStrafe?.CounterStrafes,
            c?.CounterStrafe?.FirstShotsAfterMoving,
            rt?.ScopedAcceptedCount,
            rt?.MedianAcceptedScopedMs,
            j?.ScopedStillWindows,
            j?.ScopedMedianDetrendedRmsDeg,
            rt?.EngagementCount);
    }

    private static ProfileRadarDto BuildLegacyPlaceholderRadar(Cs2FeaturesDocument f)
    {
        var accuracy = (f.Combat?.Overall?.Accuracy ?? 0) * 100;
        var medianRt = f.ReactionTime?.MedianAcceptedReactionTimeMs ?? 500;
        var rtScore = Math.Clamp(100 - medianRt / 8, 0, 100);
        var stressRatio = f.Jitter?.StressToCalmRmsRatio ?? 1;
        var calmScore = Math.Clamp(100 - (stressRatio - 1) * 120, 0, 100);
        var csRate = f.Combat?.CounterStrafe?.CounterStrafeRate ?? 0;
        var csScore = Math.Clamp(csRate * 500, 0, 100);
        var placementShare = (f.Combat?.CrosshairPlacement?.ShareWithin5Deg ?? 0) * 100;

        var axes = new List<RadarAxisDto>
        {
            new("Celność", Math.Round(accuracy, 1), "Combat.Overall.Accuracy"),
            new("Reakcja", Math.Round(rtScore, 1), "ReactionTime.MedianAccepted"),
            new("Spokój", Math.Round(calmScore, 1), "Jitter.StressToCalmRatio"),
            new("Counter-strafe", Math.Round(csScore, 1), "Combat.CounterStrafeRate"),
            new("Celownik ≤5°", Math.Round(placementShare, 1), "CrosshairPlacement.ShareWithin5Deg")
        };

        var overall = Math.Round(axes.Average(a => a.Value), 1);
        return new ProfileRadarDto(
            axes,
            overall,
            Math.Round(100 - calmScore, 1),
            "—",
            "Uproszczony profil na podstawie podstawowych metryk.",
            FromMilestoneC: false);
    }

    public IReadOnlyList<ParsedPlayerProfileJson> GetScoreboard(string sessionId)
    {
        var bundle = _catalog.GetBundle(sessionId);
        return bundle?.Parsed?.BehavioralProfiles?
            .OrderByDescending(x => x.Adr)
            .ToList() ?? new List<ParsedPlayerProfileJson>();
    }

    public HltvRatingViewDto? GetHltvRating(string sessionId)
    {
        var bundle = _catalog.GetBundle(sessionId);
        if (bundle is null)
        {
            return null;
        }

        var stored = bundle.Features.HltvRating;
        if (stored is not null)
        {
            return new HltvRatingViewDto(
                stored.KastPercent,
                stored.SituationalImpact,
                stored.FloppyImpact,
                stored.Rating20,
                stored.KillsPerRound,
                stored.DeathsPerRound,
                stored.AssistsPerRound,
                stored.Adr,
                stored.OpeningKills,
                stored.OpeningDeaths,
                stored.ClutchWins,
                stored.ClutchKills,
                stored.Rounds,
                stored.Definition);
        }

        var role = bundle.Features.Role;
        if (role is null || role.Rounds <= 0)
        {
            return null;
        }

        double? adr = null;
        if (bundle.Features.Combat?.Overall?.Damage is int dmg)
        {
            adr = dmg / (double)role.Rounds;
        }
        else
        {
            var name = bundle.Features.LocalPlayerName;
            adr = bundle.Parsed?.BehavioralProfiles?.FirstOrDefault(p =>
                name is not null && string.Equals(p.PlayerName, name, StringComparison.OrdinalIgnoreCase))?.Adr;
        }

        var computed = HltvRating.Compute(
            role.Rounds,
            role.Kills,
            role.Deaths,
            role.Assists,
            adr ?? 0d,
            role.KastRate,
            role.Opening?.OpeningKills ?? 0,
            role.Opening?.OpeningDeaths ?? 0,
            role.Clutch?.Wins ?? 0,
            role.Clutch?.ClutchKills ?? 0);

        return new HltvRatingViewDto(
            computed.KastPercent,
            computed.SituationalImpact,
            computed.FloppyImpact,
            computed.Rating20,
            computed.KillsPerRound,
            computed.DeathsPerRound,
            computed.AssistsPerRound,
            computed.Adr,
            computed.OpeningKills,
            computed.OpeningDeaths,
            computed.ClutchWins,
            computed.ClutchKills,
            computed.Rounds,
            computed.Definition);
    }

    public BestPerformerViewDto? GetBestPerformer(string sessionId)
    {
        var bundle = _catalog.GetBundle(sessionId);
        var combat = bundle?.Features.Combat;
        if (combat?.ByWeapon is not { Count: > 0 })
        {
            return null;
        }

        var buckets = combat.ByWeapon
            .Where(w => !string.IsNullOrWhiteSpace(w.Key))
            .Select(w => new WeaponCombatBucket(
                w.Key!,
                w.Shots ?? 0,
                w.Hits ?? 0,
                w.HeadshotHits ?? 0,
                w.Kills ?? 0,
                w.Damage ?? 0,
                w.Accuracy,
                w.HeadshotHitShare))
            .ToList();

        var ttkSamples = (combat.Ttk?.KillList ?? new List<CombatKillRecordJson>())
            .Select(k => new WeaponTtkSample(k.Weapon, k.TtkMs));
        var ttkMap = BestWeaponPerformer.MedianTtkByWeapon(ttkSamples);
        var picked = BestWeaponPerformer.Select(buckets, ttkMap);
        if (picked is null)
        {
            return null;
        }

        var localSteam = bundle?.Features.LocalPlayerSteamId;
        var runnersUp = buckets
            .Where(w => BestWeaponPerformer.IsGun(w.Key) && w.Kills > 0
                        && !string.Equals(BestWeaponPerformer.Normalize(w.Key), picked.WeaponKey, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(w => w.Kills)
            .ThenByDescending(w => w.Accuracy ?? 0)
            .Take(3)
            .Select(w =>
            {
                var key = BestWeaponPerformer.Normalize(w.Key);
                ttkMap.TryGetValue(key, out var ttk);
                var runnerPaint = MatchEventsService.PaintKitForWeapon(bundle?.Parsed, localSteam, key);
                var runnerSkin = _skins.TryGet(key, runnerPaint);
                var label = MatchEventsService.WeaponLabel(key);
                return new BestPerformerRunnerUpDto(
                    key,
                    label,
                    w.Kills,
                    w.Accuracy,
                    w.HeadshotHitShare,
                    ttk is double ms ? Math.Round(ms, 1) : null,
                    runnerPaint,
                    runnerSkin?.RaritySlug,
                    SkinMetaCache.FormatSkinName(label, runnerSkin),
                    runnerSkin?.ImageUrl);
            })
            .ToList();

        var paint = MatchEventsService.PaintKitForWeapon(bundle?.Parsed, localSteam, picked.WeaponKey);
        var weaponLabel = MatchEventsService.WeaponLabel(picked.WeaponKey);
        var skin = _skins.TryGet(picked.WeaponKey, paint);
        var disclaimer = skin?.ImageUrl is { Length: > 0 }
            ? SkinDisclaimer
            : BaseModelDisclaimer;

        return new BestPerformerViewDto(
            picked.WeaponKey,
            weaponLabel,
            picked.Score,
            picked.KillShare,
            picked.Accuracy,
            picked.HeadshotHitShare,
            picked.MedianTtkMs,
            picked.Kills,
            picked.Shots,
            picked.Hits,
            picked.HeadshotHits,
            picked.Damage,
            picked.TotalGunKills,
            picked.Definition,
            disclaimer,
            runnersUp,
            paint,
            skin?.RaritySlug,
            SkinMetaCache.FormatSkinName(weaponLabel, skin),
            skin?.ImageUrl);
    }

    public const string BaseModelDisclaimer =
        "Grafika to bazowy model broni (ByMyKel/CSGO-API) — w demie nie było paint kit dla tej broni.";

    public const string SkinDisclaimer =
        "Podgląd skórki z dema (paint kit) — nazwa PL z tokenów Valve / ByMyKel, obraz Steam CDN.";

    /// <summary>Legacy alias kept for older call sites / tests.</summary>
    public const string ModelDisclaimer = BaseModelDisclaimer;

    public IReadOnlyList<TrainingInsightViewDto> GetTrainingRecommendations(string sessionId)
    {
        var bundle = _catalog.GetBundle(sessionId);
        if (bundle is null)
        {
            return Array.Empty<TrainingInsightViewDto>();
        }

        if (bundle.Features.TrainingRecommendations is { Count: > 0 } stored)
        {
            return stored
                .Where(x => !string.IsNullOrWhiteSpace(x.Title))
                .Select(x => new TrainingInsightViewDto(
                    x.Id ?? "",
                    x.Area ?? "",
                    x.Title!,
                    x.Detail ?? "",
                    x.Severity ?? "info"))
                .Take(TrainingRecommendations.MaxInsights)
                .ToList();
        }

        var f = bundle.Features;
        var role = f.Role;
        var combat = f.Combat?.Overall;
        var cs = f.Combat?.CounterStrafe?.LeetifyStyle;
        var placement = f.Combat?.CrosshairPlacement;
        var jitter = f.Jitter;
        var dims = f.Profile?.Dimensions;
        var rounds = role?.Rounds ?? 0;
        double? adr = null;
        if (combat?.Damage is int dmg && rounds > 0)
        {
            adr = dmg / (double)rounds;
        }
        else if (f.LocalPlayerName is { } ln)
        {
            adr = bundle.Parsed?.BehavioralProfiles?
                .FirstOrDefault(p => string.Equals(p.PlayerName, ln, StringComparison.OrdinalIgnoreCase))?.Adr;
        }

        var input = new TrainingRecommendationInput(
            Rounds: rounds,
            KastRate: role?.KastRate,
            Adr: adr,
            SurvivalRate: role?.SurvivalRate,
            OpeningKills: role?.Opening?.OpeningKills ?? 0,
            OpeningDeaths: role?.Opening?.OpeningDeaths ?? 0,
            OpeningAttempts: role?.Opening?.Attempts ?? 0,
            OpeningAttemptRate: role?.Opening?.AttemptRate,
            OpeningSuccessRate: role?.Opening?.SuccessRate,
            ClutchSituations: role?.Clutch?.Situations ?? 0,
            ClutchWins: role?.Clutch?.Wins ?? 0,
            ClutchWinRate: role?.Clutch?.WinRate,
            UtilityGrenadesPerRound: role?.Utility?.GrenadesPerRound,
            MedianReactionTimeMs: f.ReactionTime?.MedianAcceptedReactionTimeMs,
            ScopedMedianRmsDeg: jitter is { ScopedStillWindows: >= 20 } ? jitter.ScopedMedianDetrendedRmsDeg : null,
            CalmRmsDeg: jitter?.CalmMedianDetrendedRmsDeg,
            StressToCalmRatio: jitter is { StressWindows: >= 10 } ? jitter.StressToCalmRmsRatio : null,
            Accuracy: combat is { Shots: >= 10 } ? combat.Accuracy : null,
            Shots: combat?.Shots,
            CounterStrafeGoodRatio: cs is { EligibleShots: >= 10 } ? cs.GoodRatio : null,
            CounterStrafeEligible: cs?.EligibleShots,
            CrosshairWithin5Share: placement?.ShareWithin5Deg,
            PsychomotorScore: dims?.Psychomotor,
            CombatScore: dims?.Combat,
            OverallScore: f.Profile?.Overall);

        return TrainingRecommendations.Evaluate(input)
            .Select(i => new TrainingInsightViewDto(i.Id, i.Area, i.Title, i.Detail, i.Severity))
            .ToList();
    }

    private static IReadOnlyList<SyncGateRowDto> BuildGates(SyncReportJson report)
    {
        return new List<SyncGateRowDto>
        {
            new(
                "Liczba par (≥)",
                report.MatchedPairCount,
                report.MinMatchedPairsRequired,
                report.MatchedPairCount >= report.MinMatchedPairsRequired,
                "par"),
            new(
                "Mediana |reszta| (≤)",
                report.MedianAbsResidualMs,
                report.MedianAbsResidualMaxMs,
                report.MedianAbsResidualMs <= report.MedianAbsResidualMaxMs,
                "ms"),
            new(
                "P95 |reszta| (≤)",
                report.P95AbsResidualMs,
                report.P95AbsResidualMaxMs,
                report.P95AbsResidualMs <= report.P95AbsResidualMaxMs,
                "ms"),
            new(
                "Dryf (≤)",
                report.DriftMsPerMatch,
                report.DriftMaxMsPerMatch,
                report.DriftMsPerMatch <= report.DriftMaxMsPerMatch,
                "ms/mecz")
        };
    }
}

internal sealed record HltvRatingViewDto(
    double KastPercent,
    double SituationalImpact,
    double FloppyImpact,
    double Rating20,
    double KillsPerRound,
    double DeathsPerRound,
    double AssistsPerRound,
    double Adr,
    int OpeningKills,
    int OpeningDeaths,
    int ClutchWins,
    int ClutchKills,
    int Rounds,
    string? Definition);

internal sealed record TrainingInsightViewDto(
    string Id,
    string Area,
    string Title,
    string Detail,
    string Severity);

internal sealed record BestPerformerViewDto(
    string WeaponKey,
    string WeaponLabel,
    double Score,
    double KillShare,
    double? Accuracy,
    double? HeadshotHitShare,
    double? MedianTtkMs,
    int Kills,
    int Shots,
    int Hits,
    int HeadshotHits,
    int Damage,
    int TotalGunKills,
    string Definition,
    string ModelDisclaimer,
    IReadOnlyList<BestPerformerRunnerUpDto> RunnersUp,
    int? PaintKit = null,
    string? RaritySlug = null,
    string? SkinName = null,
    string? SkinImageUrl = null);

internal sealed record BestPerformerRunnerUpDto(
    string WeaponKey,
    string WeaponLabel,
    int Kills,
    double? Accuracy,
    double? HeadshotHitShare,
    double? MedianTtkMs,
    int? PaintKit = null,
    string? RaritySlug = null,
    string? SkinName = null,
    /// <summary>Obrazek skina gracza (ByMykel CSGO-API), gdy paint kit jest znany.</summary>
    string? SkinImageUrl = null);

internal sealed record CombatSummaryDto(
    int? Shots,
    int? Hits,
    double? Accuracy,
    double? HeadshotHitShare,
    int? Kills,
    double? MedianReactionTimeMs,
    int? AcceptedEngagements,
    double? CounterStrafeRate,
    double? CrosshairMedianDeg,
    double? CrosshairWithin5Share,
    double? StressToCalmRatio,
    double? CounterStrafeLeetifyRatio = null,
    int? CounterStrafeLeetifyGood = null,
    int? CounterStrafeLeetifyEligible = null,
    double? CounterStrafeAccurateRatio = null,
    int? CounterStrafeStrictCount = null,
    int? CounterStrafeStrictEligible = null,
    int? ScopedAcceptedEngagements = null,
    double? ScopedMedianReactionTimeMs = null,
    int? ScopedStillWindows = null,
    double? ScopedJitterRmsDeg = null,
    int? Engagements = null);
