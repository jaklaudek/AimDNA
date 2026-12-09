namespace AimDNA.Ingest;

public sealed record LogCandidate(
    string MousePath,
    string? KeyboardPath,
    Guid SessionGuid,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc);

public sealed record LogPairingResult(LogCandidate? Chosen, double OverlapSeconds, string? Reason);

/// <summary>Chooses the mouse/keyboard session recorded while a demo's match was played.</summary>
public static class LogPairing
{
    /// <summary>Wall-clock error allowed between the demo's end time (GC/file time) and the logger's clock.</summary>
    public static readonly TimeSpan Slack = TimeSpan.FromMinutes(10);

    /// <summary>Share of the match that must be covered by the log session.</summary>
    public const double MinCoverage = 0.5;

    public static LogPairingResult PickBest(
        IReadOnlyList<LogCandidate> candidates,
        DateTimeOffset demoEndUtc,
        TimeSpan demoDuration)
    {
        if (candidates.Count == 0)
        {
            return new LogPairingResult(null, 0, "Brak logów myszy w folderze logów.");
        }

        var demoStart = demoEndUtc - demoDuration;
        LogCandidate? best = null;
        var bestOverlap = 0d;
        foreach (var candidate in candidates)
        {
            var from = Max(candidate.StartUtc, demoStart - Slack);
            var to = Min(candidate.EndUtc, demoEndUtc + Slack);
            var overlap = (to - from).TotalSeconds;
            if (overlap > bestOverlap)
            {
                bestOverlap = overlap;
                best = candidate;
            }
        }

        var needed = Math.Max(30, demoDuration.TotalSeconds * MinCoverage);
        if (best is null || bestOverlap < needed)
        {
            return new LogPairingResult(null, bestOverlap,
                $"Żaden log nie pokrywa meczu (najlepsze nakładanie {bestOverlap:F0} s, wymagane {needed:F0} s).");
        }

        return new LogPairingResult(best, bestOverlap, null);
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}
