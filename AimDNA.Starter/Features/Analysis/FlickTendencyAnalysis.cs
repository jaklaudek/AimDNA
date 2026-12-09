namespace AimDNA.Starter;

internal sealed record FlickTendencyBucket(
    string Key,
    int Flicks,
    int Overshoots,
    int Undershoots,
    double? OvershootShare,
    double? UndershootShare,
    double? MedianGain,
    double? MedianRelativeErrorPct);

/// <summary>Current sensitivity and the suggested change (null fields when the advice is to keep it).</summary>
/// <param name="Action">"lower", "raise", "keep", "technique" (only large flicks miss: practise, do not change sens) or "insufficient_data".</param>
internal sealed record SensitivityAdvice(
    string Action,
    double? CurrentSensitivity,
    int? Dpi,
    double? CurrentEdpi,
    double? CurrentCmPer360,
    double? SuggestedSensitivity,
    double? SuggestedEdpi,
    double? SuggestedCmPer360,
    double? ChangePct,
    string Text);

/// <param name="MedianGain">Median of moved angle / angle needed to reach the head; 1 = exact, &gt; 1 = too far (overshoot).</param>
internal sealed record FlickTendencyAnalysis(
    int AimedFlicks,
    int Overshoots,
    int Undershoots,
    int OnTarget,
    double? OvershootShare,
    double? UndershootShare,
    double? MedianGain,
    double? MedianRelativeErrorPct,
    string Tendency,
    IReadOnlyList<FlickTendencyBucket> ByAmplitude,
    SensitivityAdvice Advice,
    IReadOnlyList<AnalysisInsight> Insights,
    string Note);

/// <summary>
/// Backlog 3: systematic over/undershoot in flicks from <see cref="PsychomotorFeatures.Overshoot"/> (unscoped, aimed flicks:
/// a HasSpotted enemy head ≤ 5° from the crosshair at flick end). For each flick the angle needed to reach the head is
/// <c>required = amplitude − overshoot</c> (overshoot &gt; 0 = passed the head), the gain is <c>amplitude / required</c>.
/// A median gain clearly above 1 together with mostly overshoots points at a too-high sensitivity (and vice versa).
/// </summary>
internal static class FlickTendencyAnalyzer
{
    public const string Overshooting = "overshoot";
    public const string Undershooting = "undershoot";
    public const string Balanced = "balanced";
    public const string NoData = "insufficient_data";

    public static FlickTendencyAnalysis Compute(IReadOnlyList<FlickEvent> flicks, MouseCvars? cvars, int? dpi, AnalysisConfig config)
    {
        var samples = new List<(double Amp, double Gain, double Rel)>();
        foreach (var f in flicks)
        {
            if (f.Scoped || f.TargetUserId is null || f.TargetOvershootDeg is not double over || f.AmplitudeDeg < config.FlickMinAmplitudeDeg)
            {
                continue;
            }

            var required = f.AmplitudeDeg - over;
            if (required < 0.5d)
            {
                continue;
            }

            samples.Add((f.AmplitudeDeg, f.AmplitudeDeg / required, over / required));
        }

        FlickTendencyBucket Bucket(string key, IReadOnlyList<(double Amp, double Gain, double Rel)> s)
        {
            var o = s.Count(x => x.Rel > config.FlickRelativeTolerance);
            var u = s.Count(x => x.Rel < -config.FlickRelativeTolerance);
            return new FlickTendencyBucket(
                key,
                s.Count,
                o,
                u,
                AnalysisMath.Share(o, s.Count),
                AnalysisMath.Share(u, s.Count),
                AnalysisMath.R(AnalysisMath.Median(s.Select(x => x.Gain)), 3),
                AnalysisMath.R(AnalysisMath.Median(s.Select(x => x.Rel * 100d)), 1));
        }

        var all = Bucket("all", samples);
        var small = Bucket("small_lt5deg", samples.Where(x => x.Amp < 5d).ToList());
        var medium = Bucket("medium_5to15deg", samples.Where(x => x.Amp is >= 5d and < 15d).ToList());
        var large = Bucket("large_ge15deg", samples.Where(x => x.Amp >= 15d).ToList());
        var tendency = Tendency(all, config);
        var advice = Advice(all, small, medium, large, cvars, dpi, config);

        var insights = new List<AnalysisInsight>();
        if (advice.Action is "lower" or "raise")
        {
            insights.Add(new AnalysisInsight(
                "flick-sensitivity", "Flicki / czułość",
                advice.Action == "lower" ? "Systematycznie przestrzeliwujesz flicki" : "Systematycznie nie dociągasz flicków",
                advice.Text,
                "warning"));
        }
        else if (advice.Action == "technique")
        {
            insights.Add(new AnalysisInsight("flick-technique", "Flicki / czułość", "Długie flicki są niedokładne", advice.Text));
        }

        return new FlickTendencyAnalysis(
            all.Flicks,
            all.Overshoots,
            all.Undershoots,
            all.Flicks - all.Overshoots - all.Undershoots,
            all.OvershootShare,
            all.UndershootShare,
            all.MedianGain,
            all.MedianRelativeErrorPct,
            tendency,
            new[] { small, medium, large }.Where(b => b.Flicks > 0).ToList(),
            advice,
            insights,
            $"Aimed unscoped flicks with amplitude ≥ {config.FlickMinAmplitudeDeg}°; over/undershoot = signed error beyond " +
            $"±{config.FlickRelativeTolerance:P0} of the angle to the head. Advice needs ≥ {config.FlickMinAimedForAdvice} flicks and is " +
            $"capped at ±{config.FlickMaxSensitivityStep:P0} per step; ZAŁOŻENIE: przestrzelenie wynika z czułości, a nie np. z celowego " +
            "\"flick-and-adjust\" — sprawdzaj radę na 3+ meczach przed zmianą. cm/360 i eDPI tylko gdy DPI jest wpisane w ustawieniach loggera.");
    }

    internal static string Tendency(FlickTendencyBucket all, AnalysisConfig config) =>
        all.Flicks < config.FlickMinAimedForAdvice || all.MedianGain is null ? NoData
        : all.MedianGain >= config.FlickHighGain && all.OvershootShare >= 0.5 ? Overshooting
        : all.MedianGain <= config.FlickLowGain && all.UndershootShare >= 0.5 ? Undershooting
        : Balanced;

    internal static SensitivityAdvice Advice(
        FlickTendencyBucket all,
        FlickTendencyBucket small,
        FlickTendencyBucket medium,
        FlickTendencyBucket large,
        MouseCvars? cvars,
        int? dpi,
        AnalysisConfig config)
    {
        var sens = cvars?.Sensitivity;
        double? edpi = sens is double s0 && dpi is int d0 ? Math.Round(s0 * d0, 1) : null;
        double? cm = CmPer360(sens, cvars?.MYaw, dpi);
        SensitivityAdvice Keep(string action, string text) =>
            new(action, sens, dpi, edpi, cm, null, null, null, null, text);

        var tendency = Tendency(all, config);
        if (tendency == NoData)
        {
            return Keep(NoData, $"Za mało celowanych flicków ({all.Flicks}, potrzeba ≥ {config.FlickMinAimedForAdvice}) na radę o czułości.");
        }

        if (tendency == Balanced)
        {
            var smallOk = small.Flicks >= 5 && small.MedianGain is >= 0.92 and <= 1.08;
            var largeOff = large.Flicks >= 5 && large.MedianGain is double lg && (lg >= 1.15 || lg <= 0.85);
            if (smallOk && largeOff)
            {
                var dir = large.MedianGain >= 1.15 ? "przestrzeliwujesz" : "nie dociągasz";
                return Keep("technique",
                    $"Krótkie flicki są celne (gain {small.MedianGain:0.00}), ale długie (≥ 15°) {dir} (gain {large.MedianGain:0.00}). " +
                    "To kwestia techniki dużych ruchów (ramię), nie czułości — ćwicz flicki o dużej amplitudzie, czułości nie zmieniaj.");
            }

            return Keep("keep", $"Flicki bez systematycznego błędu (mediana gain {all.MedianGain:0.00}) — czułość pasuje.");
        }

        var gain = all.MedianGain!.Value;
        var factor = Math.Clamp(1d / gain, 1d - config.FlickMaxSensitivityStep, 1d + config.FlickMaxSensitivityStep);
        var action = factor < 1d ? "lower" : "raise";
        double? newSens = sens is double s ? Math.Round(s * factor, 2) : null;
        double? newEdpi = newSens is double ns && dpi is int d ? Math.Round(ns * d, 1) : null;
        var newCm = CmPer360(newSens, cvars?.MYaw, dpi);
        var pct = Math.Round((factor - 1d) * 100d, 1);
        var shares = action == "lower"
            ? $"{AnalysisMath.Pct(all.OvershootShare)} celowanych flicków mija głowę za daleko"
            : $"{AnalysisMath.Pct(all.UndershootShare)} celowanych flicków kończy się przed głową";
        var sensText = newSens is null
            ? $"zmień sensitivity o {pct:+0.#;-0.#}%"
            : $"sensitivity {sens:0.###} → {newSens:0.##}" +
              (newEdpi is null ? " (wpisz DPI w ustawieniach loggera, by zobaczyć eDPI i cm/360)" : $", eDPI {edpi:0} → {newEdpi:0}") +
              (newCm is null ? "" : $", {cm:0.#} → {newCm:0.#} cm/360");
        var text = $"{shares} (mediana gain {gain:0.00}, {all.Flicks} flicków). Propozycja: {sensText}. " +
                   "Zmieniaj stopniowo i sprawdź na kolejnych 3 meczach.";
        return new SensitivityAdvice(action, sens, dpi, edpi, cm, newSens, newEdpi, newCm, pct, text);
    }

    /// <summary>Physical mouse travel for a full turn: 360 / (sens × m_yaw × DPI) inches → cm.</summary>
    internal static double? CmPer360(double? sensitivity, double? mYaw, int? dpi)
    {
        if (sensitivity is not > 0 || dpi is not > 0)
        {
            return null;
        }

        var yaw = mYaw is > 0 ? mYaw.Value : 0.022d;
        return Math.Round(360d / (sensitivity.Value * yaw * dpi.Value) * AnalysisMath.CmPerInch, 2);
    }
}
