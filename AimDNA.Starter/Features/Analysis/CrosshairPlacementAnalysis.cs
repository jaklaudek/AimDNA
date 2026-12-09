namespace AimDNA.Starter;

/// <summary>One engagement opening: where the enemy head was relative to the crosshair when it first appeared on screen.</summary>
/// <param name="PitchOffsetDeg">&gt; 0 = the head was above the crosshair (crosshair too low).</param>
/// <param name="YawOffsetDeg">&gt; 0 = the head was to the right of the crosshair.</param>
/// <param name="Outcome">"won" = local killed this enemy, "lost" = this enemy killed the local player, "none" = neither, within the outcome window.</param>
internal sealed record PlacementPoint(
    int Tick,
    int? RoundIndex,
    int EnemyUserId,
    string? Side,
    string? Weapon,
    bool Scoped,
    double DistanceUnits,
    string DistanceBand,
    double AngleDeg,
    double YawOffsetDeg,
    double PitchOffsetDeg,
    string Outcome);

internal sealed record PlacementBucket(
    string Key,
    int Engagements,
    double? MedianAngleDeg,
    double? ShareWithin5Deg,
    double? MedianPitchOffsetDeg,
    int DuelsWon,
    int DuelsLost,
    double? DuelWinRate);

/// <param name="Score">0–100: 100 at a median angle ≤ 1°, 0 at ≥ 20° (logarithmic in between).</param>
/// <param name="VerticalBias">"too_low" (heads mostly above the crosshair), "too_high", "ok" or "insufficient_data".</param>
internal sealed record CrosshairPlacementAnalysis(
    int Engagements,
    double? MedianAngleDeg,
    double? P75AngleDeg,
    double? ShareWithin2Deg,
    double? ShareWithin5Deg,
    double? ShareOver15Deg,
    double? MedianAbsYawDeg,
    double? MedianPitchOffsetDeg,
    double? ShareHeadAboveCrosshair,
    string VerticalBias,
    double? Score,
    double? DuelWinRateWithin5Deg,
    double? DuelWinRateOver5Deg,
    IReadOnlyList<PlacementBucket> ByDistance,
    IReadOnlyList<PlacementBucket> BySide,
    IReadOnlyList<PlacementBucket> ByWeaponClass,
    IReadOnlyList<PlacementPoint> Points,
    IReadOnlyList<AnalysisInsight> Insights,
    string Note);

/// <summary>
/// Backlog 2: crosshair placement before contact, built on the engagement openings of <see cref="FovOnsetDetector"/>
/// (enemy HasSpotted and its head inside the game image). Adds the vertical bias, distance / side / weapon breakdowns,
/// duel outcome by placement and a 0–100 score. <see cref="Points"/> is the scatter for the dashboard (yaw vs pitch offset).
/// </summary>
internal static class CrosshairPlacementAnalyzer
{
    public const string BiasTooLow = "too_low";
    public const string BiasTooHigh = "too_high";
    public const string BiasOk = "ok";
    public const string NoData = "insufficient_data";

    public static CrosshairPlacementAnalysis Compute(MatchInputs inputs, IReadOnlyList<FovOnset> openings, AnalysisConfig config)
    {
        var deaths = (inputs.Demo.CombatEvents ?? Array.Empty<Cs2CombatEvent>())
            .Where(e => e.EventType == "player_death" && e.Tick.HasValue)
            .ToList();
        var points = new List<PlacementPoint>();
        foreach (var o in openings.OrderBy(o => o.OnsetTimeMs))
        {
            var outcome = "none";
            foreach (var d in deaths.Where(d => d.Tick >= o.Tick).OrderBy(d => d.Tick))
            {
                if (inputs.Sync.MsAtTick(d.Tick!.Value) - o.OnsetTimeMs > config.PlacementOutcomeWindowMs)
                {
                    break;
                }

                if (inputs.Local.Matches(d.AttackerUserId, d.AttackerSteamId) && d.VictimUserId == o.EnemyUserId)
                {
                    outcome = "won";
                    break;
                }

                if (inputs.Local.Matches(d.VictimUserId, d.VictimSteamId) && d.AttackerUserId == o.EnemyUserId)
                {
                    outcome = "lost";
                    break;
                }
            }

            var side = inputs.LocalTrack.FrameAtOrBefore(o.Tick)?.TeamSide;
            points.Add(new PlacementPoint(
                o.Tick,
                o.RoundIndex,
                o.EnemyUserId,
                SideKey(side),
                AnalysisMath.NormalizeWeapon(o.LocalWeapon),
                o.LocalScoped,
                o.DistanceUnits,
                DistanceBand(o.DistanceUnits, config),
                o.AngleOffAxisDeg,
                o.YawOffsetDeg,
                o.PitchOffsetDeg,
                outcome));
        }

        return Summarize(points, config);
    }

    /// <summary>Aggregates (separate so tests and other callers can feed points directly).</summary>
    internal static CrosshairPlacementAnalysis Summarize(IReadOnlyList<PlacementPoint> points, AnalysisConfig config)
    {
        var angles = points.Select(p => p.AngleDeg).ToList();
        var median = AnalysisMath.R(AnalysisMath.Median(angles), 3);
        var pitchMedian = AnalysisMath.R(AnalysisMath.Median(points.Select(p => p.PitchOffsetDeg)), 3);
        var bias = points.Count < config.PlacementMinEngagements || pitchMedian is null ? NoData
            : pitchMedian > config.PlacementVerticalBiasDeg ? BiasTooLow
            : pitchMedian < -config.PlacementVerticalBiasDeg ? BiasTooHigh
            : BiasOk;
        double? score = median is double m ? Math.Round(ScoreFor(m), 1) : null;
        var within5 = points.Where(p => p.AngleDeg <= 5d).ToList();
        var over5 = points.Where(p => p.AngleDeg > 5d).ToList();

        var byDistance = new[] { "close", "mid", "far" }
            .Select(k => Bucket(k, points.Where(p => p.DistanceBand == k).ToList()))
            .Where(b => b.Engagements > 0)
            .ToList();
        var bySide = points.Where(p => p.Side is not null).GroupBy(p => p.Side!).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => Bucket(g.Key, g.ToList()))
            .ToList();
        var byClass = points.GroupBy(p => WeaponClass(p.Weapon, p.Scoped)).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => Bucket(g.Key, g.ToList()))
            .ToList();

        var result = new CrosshairPlacementAnalysis(
            points.Count,
            median,
            AnalysisMath.Quantile(angles, 0.75),
            AnalysisMath.Share(points.Count(p => p.AngleDeg <= 2d), points.Count),
            AnalysisMath.Share(within5.Count, points.Count),
            AnalysisMath.Share(points.Count(p => p.AngleDeg > 15d), points.Count),
            AnalysisMath.R(AnalysisMath.Median(points.Select(p => Math.Abs(p.YawOffsetDeg))), 3),
            pitchMedian,
            AnalysisMath.Share(points.Count(p => p.PitchOffsetDeg > 0), points.Count),
            bias,
            score,
            WinRate(within5),
            WinRate(over5),
            byDistance,
            bySide,
            byClass,
            points,
            Array.Empty<AnalysisInsight>(),
            "Engagement openings = first FOV onset of each engagement (respots merged, same grouping as RT v2). " +
            "Offsets are angles from the crosshair to the enemy head (origin + eye height); pitch > 0 = head above the crosshair. " +
            $"Outcome = kill / death between the pair within {config.PlacementOutcomeWindowMs:0} ms. Distance bands: close < " +
            $"{config.PlacementCloseMaxUnits:0} u, mid < {config.PlacementMidMaxUnits:0} u, far beyond (1 u ≈ 2.54 cm). " +
            "Score = 100 × (1 − ln(1 + max(0, median − 1)) / ln 20), clamped to 0–100.");
        return result with { Insights = Insights(result, config) };
    }

    /// <summary>100 at ≤ 1°, 0 at ≥ 20°, logarithmic in between (most of the gain is in the first few degrees).</summary>
    internal static double ScoreFor(double medianAngleDeg)
    {
        var x = Math.Max(0d, medianAngleDeg - 1d);
        return Math.Clamp(100d * (1d - Math.Log(1d + x) / Math.Log(20d)), 0d, 100d);
    }

    internal static string DistanceBand(double units, AnalysisConfig config) =>
        units < config.PlacementCloseMaxUnits ? "close" : units < config.PlacementMidMaxUnits ? "mid" : "far";

    internal static string? SideKey(string? teamSide) => teamSide switch
    {
        "Terrorist" or "T" => "T",
        "CounterTerrorist" or "CT" => "CT",
        _ => null
    };

    internal static string WeaponClass(string? weapon, bool scoped)
    {
        var w = AnalysisMath.NormalizeWeapon(weapon) ?? "";
        if (w is "weapon_awp" or "weapon_ssg08" or "weapon_scar20" or "weapon_g3sg1")
        {
            return scoped ? "sniper_scoped" : "sniper_unscoped";
        }

        if (w is "weapon_glock" or "weapon_usp_silencer" or "weapon_hkp2000" or "weapon_p250" or "weapon_deagle" or "weapon_fiveseven"
            or "weapon_elite" or "weapon_tec9" or "weapon_cz75a" or "weapon_revolver")
        {
            return "pistol";
        }

        if (w is "weapon_mp9" or "weapon_mac10" or "weapon_mp7" or "weapon_mp5sd" or "weapon_ump45" or "weapon_p90" or "weapon_bizon")
        {
            return "smg";
        }

        if (w is "weapon_ak47" or "weapon_m4a1" or "weapon_m4a1_silencer" or "weapon_galilar" or "weapon_famas" or "weapon_aug" or "weapon_sg556")
        {
            return "rifle";
        }

        return "other";
    }

    private static PlacementBucket Bucket(string key, IReadOnlyList<PlacementPoint> pts)
    {
        var won = pts.Count(p => p.Outcome == "won");
        var lost = pts.Count(p => p.Outcome == "lost");
        return new PlacementBucket(
            key,
            pts.Count,
            AnalysisMath.R(AnalysisMath.Median(pts.Select(p => p.AngleDeg)), 3),
            AnalysisMath.Share(pts.Count(p => p.AngleDeg <= 5d), pts.Count),
            AnalysisMath.R(AnalysisMath.Median(pts.Select(p => p.PitchOffsetDeg)), 3),
            won,
            lost,
            AnalysisMath.Share(won, won + lost));
    }

    private static double? WinRate(IReadOnlyList<PlacementPoint> pts)
    {
        var won = pts.Count(p => p.Outcome == "won");
        var lost = pts.Count(p => p.Outcome == "lost");
        return AnalysisMath.Share(won, won + lost);
    }

    private static IReadOnlyList<AnalysisInsight> Insights(CrosshairPlacementAnalysis a, AnalysisConfig config)
    {
        var list = new List<AnalysisInsight>();
        if (a.Engagements < config.PlacementMinEngagements)
        {
            return list;
        }

        if (a.VerticalBias == BiasTooLow)
        {
            list.Add(new AnalysisInsight("placement-too-low", "Crosshair placement",
                "Celownik trzymany za nisko",
                $"W {AnalysisMath.Pct(a.ShareHeadAboveCrosshair)} kontaktów głowa wroga była nad celownikiem (mediana {a.MedianPitchOffsetDeg:0.0}° w pionie). " +
                "Trzymaj celownik na wysokości głowy przy chodzeniu po mapie — mniej korekty w pionie przed strzałem.",
                "warning"));
        }
        else if (a.VerticalBias == BiasTooHigh)
        {
            list.Add(new AnalysisInsight("placement-too-high", "Crosshair placement",
                "Celownik trzymany za wysoko",
                $"Mediana przesunięcia w pionie {a.MedianPitchOffsetDeg:0.0}° (głowa pod celownikiem). Obniż celownik do linii głów na typowych kątach."));
        }

        if (a.MedianAngleDeg is > 8d)
        {
            list.Add(new AnalysisInsight("placement-far", "Crosshair placement",
                "Duży kąt do głowy przy pojawieniu się wroga",
                $"Mediana {a.MedianAngleDeg:0.0}° (wynik {a.Score:0}/100), tylko {AnalysisMath.Pct(a.ShareWithin5Deg)} kontaktów ≤ 5°. " +
                "Pre-aimuj kąty, z których wróg może wyjść, zamiast patrzeć w ścianę lub podłogę.",
                "warning"));
        }

        if (a.DuelWinRateWithin5Deg is double w && a.DuelWinRateOver5Deg is double o && w - o >= 0.15)
        {
            list.Add(new AnalysisInsight("placement-pays-off", "Crosshair placement",
                "Dobre ustawienie celownika wygrywa pojedynki",
                $"Pojedynki z celownikiem ≤ 5° od głowy: {AnalysisMath.Pct(w)} wygranych, dalej: {AnalysisMath.Pct(o)}."));
        }

        return list;
    }
}
