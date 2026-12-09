using System.Text.RegularExpressions;

namespace AimDNA.Ingest;

/// <summary>One demo (and its optional <c>.dem.info</c>) found in the game's <c>csgo\replays</c> folder.</summary>
public sealed record ReplayEntry(
    ReplayFileName Name,
    string? DemoPath,
    string? InfoPath,
    DemoInfo? Info,
    bool DemoComplete);

public static class ReplayMatcher
{
    /// <summary>
    /// A replay belongs to a job when the match id in <c>.dem.info</c> equals the job's, or when the reservation id
    /// in the file name equals the share code's "outcome id" and the 16-bit token equals <c>tv_port &amp; 0xFFFF</c>.
    /// </summary>
    public static bool Matches(IngestJob job, ReplayEntry replay)
    {
        if (job.MatchId is { } matchId && replay.Info is { MatchId: > 0 } info && info.MatchId == (ulong)matchId)
        {
            return true;
        }

        return job.ReservationId is { } reservation &&
               job.Token is { } token &&
               replay.Name.ReservationId == reservation &&
               (ushort)(replay.Name.TvPort & 0xFFFF) == token;
    }
}

/// <summary>
/// Scans the replays folder. A demo counts as complete once its size has not changed for
/// <see cref="StableFor"/> and the file can be opened exclusively (the game is done writing it).
/// </summary>
public sealed class ReplayScanner
{
    private readonly Func<DateTimeOffset> _clock;
    private readonly Dictionary<string, (long Size, DateTimeOffset Since)> _sizes = new(StringComparer.OrdinalIgnoreCase);

    public ReplayScanner(Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public TimeSpan StableFor { get; init; } = TimeSpan.FromSeconds(6);

    public IReadOnlyList<ReplayEntry> Scan(string directory)
    {
        var result = new List<ReplayEntry>();
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return result;
        }

        var now = _clock();
        var byName = new Dictionary<string, (string? Dem, string? Info, ReplayFileName Name)>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFiles(directory, "match730_*"))
        {
            var name = ReplayFileName.TryParse(path);
            if (name is null)
            {
                continue;
            }

            var isInfo = path.EndsWith(".info", StringComparison.OrdinalIgnoreCase);
            var isDem = path.EndsWith(".dem", StringComparison.OrdinalIgnoreCase);
            if (!isInfo && !isDem)
            {
                continue;
            }

            byName.TryGetValue(name.BaseName, out var entry);
            byName[name.BaseName] = (isDem ? path : entry.Dem, isInfo ? path : entry.Info, name);
        }

        foreach (var (_, (dem, info, name)) in byName)
        {
            var complete = dem is not null && IsComplete(dem, now);
            var parsed = info is null ? null : DemoInfo.TryParseFile(info);
            result.Add(new ReplayEntry(name, dem, info, parsed, complete));
        }

        var alive = result.Where(r => r.DemoPath is not null).Select(r => r.DemoPath!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var stale in _sizes.Keys.Where(k => !alive.Contains(k)).ToList())
        {
            _sizes.Remove(stale);
        }

        return result;
    }

    private bool IsComplete(string demoPath, DateTimeOffset now)
    {
        long size;
        try
        {
            size = new FileInfo(demoPath).Length;
        }
        catch
        {
            return false;
        }

        if (size <= 0)
        {
            return false;
        }

        if (!_sizes.TryGetValue(demoPath, out var seen) || seen.Size != size)
        {
            _sizes[demoPath] = (size, now);
            return false;
        }

        if (now - seen.Since < StableFor)
        {
            return false;
        }

        try
        {
            using var _ = new FileStream(demoPath, FileMode.Open, FileAccess.Read, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }
}

public static class SteamLocator
{
    private const string GameRelative = @"steamapps\common\Counter-Strike Global Offensive\game\csgo\replays";

    /// <summary>Library roots listed in <c>libraryfolders.vdf</c> (<c>"path"  "D:\\SteamLibrary"</c>).</summary>
    public static IReadOnlyList<string> ParseLibraryPaths(string vdfText)
    {
        var list = new List<string>();
        foreach (Match m in Regex.Matches(vdfText, "\"path\"\\s+\"(?<p>[^\"]+)\"", RegexOptions.IgnoreCase))
        {
            list.Add(m.Groups["p"].Value.Replace(@"\\", @"\", StringComparison.Ordinal));
        }

        return list;
    }

    public static IEnumerable<string> CandidateReplayDirectories(string? steamRoot)
    {
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(steamRoot))
        {
            roots.Add(steamRoot);
            var vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
            {
                try
                {
                    roots.AddRange(ParseLibraryPaths(File.ReadAllText(vdf)));
                }
                catch
                {
                    // Unreadable library list: fall back to the main root.
                }
            }
        }

        return roots.Distinct(StringComparer.OrdinalIgnoreCase).Select(r => Path.Combine(r, GameRelative));
    }

    public static string? SteamRoot()
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
                if (key?.GetValue("SteamPath") is string path && Directory.Exists(path))
                {
                    return Path.GetFullPath(path);
                }
            }
            catch
            {
                // Registry not accessible.
            }
        }

        var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
        return Directory.Exists(fallback) ? fallback : null;
    }

    /// <summary>First existing replays folder; otherwise the most likely one (so a watcher can be armed early).</summary>
    public static string? FindReplaysDirectory()
    {
        var candidates = CandidateReplayDirectories(SteamRoot()).ToList();
        return candidates.FirstOrDefault(Directory.Exists) ?? candidates.FirstOrDefault();
    }
}
