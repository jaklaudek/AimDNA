namespace AimDNA.Ingest;

/// <summary>
/// HLTV Rating 2.0 approximation ported from the publicly documented Floppy/hltv-rating (MIT) coefficients
/// (reverse-engineered linear model: KAST %, KPR, DPR, Impact, ADR). This is Rating 2.0, not Rating 3.0.
/// Impact for the rating uses the Floppy proxy <c>2.13·KPR + 0.42·APR − 0.41</c>; the dashboard also exposes a
/// situational Impact built from opening duels and clutches (entry + 1vX).
/// </summary>
public static class HltvRating
{
    public const double KastCoef = 0.0073;
    public const double KprCoef = 0.3591;
    public const double DprCoef = -0.5329;
    public const double ImpactCoef = 0.2372;
    public const double AdrCoef = 0.0032;
    public const double Intercept = 0.1587;

    public const double ImpactKprCoef = 2.13;
    public const double ImpactAprCoef = 0.42;
    public const double ImpactIntercept = -0.41;

    /// <summary>Floppy Impact proxy from kills/assists per round.</summary>
    public static double ImpactFromRates(double kpr, double apr) =>
        Round(ImpactKprCoef * kpr + ImpactAprCoef * apr + ImpactIntercept);

    /// <summary>
    /// Situational Impact from opening duels and clutches (AimDNA definition for the Impact column).
    /// Anchored near 1.0 for a neutral opener (~0 opening differential, rare clutche).
    /// </summary>
    public static double ImpactFromOpeningsAndClutches(
        int rounds,
        int openingKills,
        int openingDeaths,
        int clutchWins,
        int clutchKills)
    {
        if (rounds <= 0)
        {
            return 0d;
        }

        var openingDiff = (openingKills - openingDeaths) / (double)rounds;
        var clutch = (clutchWins + 0.25d * clutchKills) / (double)rounds;
        return Round(1.0 + 2.5 * openingDiff + 4.0 * clutch);
    }

    /// <summary>
    /// Rating 2.0. <paramref name="kastPercent"/> is 0–100 (not 0–1).
    /// <paramref name="impact"/> should be the Floppy impact proxy when matching published coefficients.
    /// </summary>
    public static double Rating20(double kastPercent, double kpr, double dpr, double impact, double adr) =>
        Round(
            KastCoef * kastPercent
            + KprCoef * kpr
            + DprCoef * dpr
            + ImpactCoef * impact
            + AdrCoef * adr
            + Intercept);

    public static HltvRatingBreakdown Compute(
        int rounds,
        int kills,
        int deaths,
        int assists,
        double adr,
        double? kastRate,
        int openingKills = 0,
        int openingDeaths = 0,
        int clutchWins = 0,
        int clutchKills = 0)
    {
        if (rounds <= 0)
        {
            return new HltvRatingBreakdown(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, null);
        }

        var kpr = kills / (double)rounds;
        var dpr = deaths / (double)rounds;
        var apr = assists / (double)rounds;
        var kast = kastRate ?? 0d;
        var kastPercent = kast <= 1.0001 ? kast * 100d : kast;
        var floppyImpact = ImpactFromRates(kpr, apr);
        var situationalImpact = ImpactFromOpeningsAndClutches(rounds, openingKills, openingDeaths, clutchWins, clutchKills);
        var rating = Rating20(kastPercent, kpr, dpr, floppyImpact, adr);

        return new HltvRatingBreakdown(
            Round(kastPercent),
            Round(kpr),
            Round(dpr),
            Round(apr),
            Round(adr),
            Round(floppyImpact),
            Round(situationalImpact),
            Round(rating),
            openingKills,
            openingDeaths,
            clutchWins,
            clutchKills,
            rounds,
            "Rating 2.0 ≈ 0.0073·KAST% + 0.3591·KPR − 0.5329·DPR + 0.2372·Impact + 0.0032·ADR + 0.1587 (Floppy/hltv-rating, MIT). "
            + "Impact w ratingu = 2.13·KPR + 0.42·APR − 0.41. Impact sytuacyjny (kolumna) = openingi + clutche.");
    }

    private static double Round(double value) => Math.Round(value, 3);
}

public sealed record HltvRatingBreakdown(
    double KastPercent,
    double KillsPerRound,
    double DeathsPerRound,
    double AssistsPerRound,
    double Adr,
    double FloppyImpact,
    double SituationalImpact,
    double Rating20,
    int OpeningKills,
    int OpeningDeaths,
    int ClutchWins,
    int ClutchKills,
    int Rounds,
    string? Definition);
