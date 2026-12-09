namespace AimDNA.Ingest;

public sealed record RetentionReport(IReadOnlyList<string> Deleted, IReadOnlyList<string> Kept, string? Skipped);

/// <summary>What gets deleted once a match is safely in SQLite.</summary>
public sealed class Retention
{
    private readonly MatchStore _store;
    private readonly Func<DateTimeOffset> _clock;

    public Retention(MatchStore store, Func<DateTimeOffset>? clock = null)
    {
        _store = store;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// Removes the job's working directory (parsed JSON, fused/rt/features files) and, unless
    /// <paramref name="keepDemo"/> is set, the demo with its <c>.dem.info</c>/<c>.bz2</c>.
    /// Nothing is touched unless the match is verifiably in the database.
    /// </summary>
    public RetentionReport CleanupAfterSuccess(
        long matchId,
        string? workDirectory,
        string? demoPath,
        string? infoPath,
        bool keepDemo,
        bool deleteDemoFiles = true)
    {
        var counts = _store.CountRows(matchId);
        if (!_store.Exists(matchId) || counts.Documents < 2)
        {
            return new RetentionReport(Array.Empty<string>(), Array.Empty<string>(),
                "Mecz nie jest w pełni zapisany w bazie - nic nie usunięto.");
        }

        var deleted = new List<string>();
        var kept = new List<string>();

        if (!string.IsNullOrWhiteSpace(workDirectory) && Directory.Exists(workDirectory))
        {
            try
            {
                Directory.Delete(workDirectory, recursive: true);
                deleted.Add(workDirectory);
            }
            catch (IOException)
            {
                kept.Add(workDirectory);
            }
        }

        var demoFiles = new List<string>();
        if (!string.IsNullOrWhiteSpace(demoPath))
        {
            demoFiles.Add(demoPath);
            demoFiles.Add(demoPath + ".bz2");
        }

        if (!string.IsNullOrWhiteSpace(infoPath))
        {
            demoFiles.Add(infoPath);
        }

        foreach (var path in demoFiles.Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists))
        {
            if (keepDemo || !deleteDemoFiles || !IsDemoArtifact(path))
            {
                kept.Add(path);
                continue;
            }

            try
            {
                File.Delete(path);
                deleted.Add(path);
            }
            catch (IOException)
            {
                kept.Add(path);
            }
        }

        return new RetentionReport(deleted, kept, null);
    }

    /// <summary>Deletes the mouse/keyboard logs of sessions whose retention period ended.</summary>
    public int PurgeExpiredLogs()
    {
        var count = 0;
        foreach (var (guid, mouse, keyboard) in _store.SessionsDueForDeletion(_clock()))
        {
            foreach (var path in new[] { mouse, keyboard }.Where(p => !string.IsNullOrWhiteSpace(p)))
            {
                try
                {
                    if (File.Exists(path))
                    {
                        File.Delete(path!);
                        count++;
                    }
                }
                catch (IOException)
                {
                    // Locked file: retried on the next sweep.
                }
            }

            _store.ForgetSessionFiles(guid);
        }

        return count;
    }

    /// <summary>Removes demo files of jobs that failed for good and are older than <paramref name="days"/>.</summary>
    public int PurgeFailedDemos(IEnumerable<IngestJob> jobs, int days)
    {
        var cutoff = _clock() - TimeSpan.FromDays(days);
        var count = 0;
        foreach (var job in jobs.Where(j => j.State is JobStates.Failed or JobStates.Expired && j.UpdatedUtc < cutoff))
        {
            foreach (var path in new[] { job.DemoPath, job.InfoPath }.Where(p => !string.IsNullOrWhiteSpace(p)))
            {
                try
                {
                    if (File.Exists(path) && IsDemoArtifact(path!))
                    {
                        File.Delete(path!);
                        count++;
                    }
                }
                catch (IOException)
                {
                    // Retried later.
                }
            }
        }

        return count;
    }

    /// <summary>Guards against deleting arbitrary user files: only game demo artefacts are ever removed.</summary>
    public static bool IsDemoArtifact(string path)
    {
        var name = Path.GetFileName(path);
        return name.EndsWith(".dem", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".dem.info", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".dem.bz2", StringComparison.OrdinalIgnoreCase);
    }
}
