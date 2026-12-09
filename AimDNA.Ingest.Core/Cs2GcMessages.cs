using SteamKit2.GC.CSGO.Internal;

namespace AimDNA.Ingest;

/// <summary>Pulls the demo CDN URL from a CS2 GC <c>MatchList</c> (Valve stores it in roundstats <c>map</c>).</summary>
public static class Cs2MatchListDemoUrl
{
    public static string? Extract(CMsgGCCStrike15_v2_MatchList? list)
    {
        if (list?.matches is not { Count: > 0 })
        {
            return null;
        }

        foreach (var match in list.matches)
        {
            var rounds = match.roundstatsall;
            if (rounds is not { Count: > 0 })
            {
                continue;
            }

            for (var i = rounds.Count - 1; i >= 0; i--)
            {
                var map = rounds[i].map;
                if (!string.IsNullOrWhiteSpace(map) &&
                    map.StartsWith("http", StringComparison.OrdinalIgnoreCase) &&
                    DemoDownloader.IsAllowedUrl(map))
                {
                    return map.Trim();
                }
            }
        }

        return null;
    }
}
