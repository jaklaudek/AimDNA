using System.Globalization;
using System.Runtime.InteropServices;
using AimDNA.Ingest;

namespace AimDNA.Starter;

/// <summary>
/// <c>AimDNA.Starter.exe ingest …</c>
/// <list type="bullet">
/// <item><c>run --job &lt;id&gt;</c> — the background worker started by the tray (runs at IDLE priority);</item>
/// <item><c>import --demo|--parsed … [--mouse] [--keyboard] [--features] [--steam] [--end-utc] [--match-id]</c> — one match, no Steam;</item>
/// <item><c>migrate --dir &lt;session dir&gt;… [--dry-run]</c> — legacy session folders (parsed JSON / .dem + logs);</item>
/// <item><c>poll</c> — one Steam Web API check (uses the DPAPI secrets) and prints what was found;</item>
/// <item><c>status</c> — database path, matches and the job queue;</item>
/// <item><c>gc-login --user &lt;konto&gt; [--password-stdin|--password-env NAME]</c> — one-time Steam GC login (game closed); password never on argv;</item>
/// <item><c>gc-status</c> — exit 0 if a GC session is stored (used by Start-AimDNA);</item>
/// <item><c>resolve-demo --share CSGO-…</c> — resolve share code → replay CDN URL via GC (smoke-test);</item>
/// <item><c>fetch-demo --job &lt;id&gt;|--share CSGO-…</c> — GC resolve + CDN download into the job / work folder;</item>
/// <item><c>ui-snapshot --out &lt;png&gt;</c> — renders the settings dialog with sample data;</item>
/// <item><c>tray-snapshot --out &lt;png&gt;</c> — renders the tray popup with sample status;</item>
/// <item><c>bridge-demo --dir &lt;folder&gt;</c> — the coordinator and its local Web bridge on isolated data (demo/tests).</item>
/// </list>
/// </summary>
internal static class IngestCli
{
    public static int Run(string[] args)
    {
        try
        {
            var command = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
            var rest = args.Skip(1).ToArray();
            return command switch
            {
                "run" => RunJob(rest),
                "reprocess" => Reprocess(rest),
                "import" => Import(rest),
                "migrate" => Migrate(rest),
                "poll" => Poll(),
                "status" => Status(),
                "gc-login" => GcLogin(rest),
                "gc-status" => GcStatus(),
                "resolve-demo" => ResolveDemo(rest),
                "fetch-demo" => FetchDemo(rest),
                "ui-snapshot" => UiSnapshot(rest),
                "tray-snapshot" => TraySnapshot(rest),
                "bridge-demo" => BridgeDemo(rest),
                _ => Fail("Nieznane polecenie ingest. Dostępne: run, reprocess, import, migrate, poll, status, gc-login, gc-status, resolve-demo, fetch-demo, ui-snapshot, tray-snapshot, bridge-demo.")
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }

    private static (AppSettings Settings, IngestDb Db) Open()
    {
        var settings = new AppSettingsStore().Load();
        return (settings, IngestDb.OpenReadWrite(settings.EffectiveIngest.EffectiveDatabasePath()));
    }

    private static string? Arg(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static bool HasFlag(string[] args, string name) =>
        Array.IndexOf(args, name) >= 0;

    private static int RunJob(string[] args)
    {
        var (settings, db) = Open();
        var ingest = settings.EffectiveIngest;
        if (!long.TryParse(Arg(args, "--job"), NumberStyles.None, CultureInfo.InvariantCulture, out var jobId))
        {
            return Fail("run wymaga --job <id>.");
        }

        BackgroundPriority.Enter();
        var queue = new JobQueue(db);
        var store = new MatchStore(db);
        var job = queue.Get(jobId);
        if (job is null || job.State != JobStates.Processing)
        {
            return Fail($"Zadanie {jobId} nie jest w stanie 'processing'.");
        }

        var workDir = Path.Combine(IngestSettings.DefaultWorkRoot(), $"job-{jobId}");
        try
        {
            if (job.DemoPath is null || !File.Exists(job.DemoPath))
            {
                queue.Fail(jobId, "Plik demo zniknął przed przetwarzaniem.", JobStates.DemoPending);
                return 2;
            }

            if (job is { Source: JobSources.Manual } && job.Manual is { } manual && string.IsNullOrWhiteSpace(manual.SelectedSteamId))
            {
                switch (TryManualParseAndListPlayers(queue, store, jobId, ref job, manual, workDir))
                {
                    case ManualListResult.Failed:
                        return 1;
                    case ManualListResult.AwaitingUser:
                        Console.WriteLine($"OK awaiting_player job={jobId}");
                        return 0;
                    case ManualListResult.Continue:
                        job = queue.Get(jobId)!;
                        break;
                }
            }

            var pipeline = new IngestPipeline(store, step => queue.SetStep(jobId, step));
            var result = pipeline.RunAsync(RequestFor(settings, ingest, job, workDir)).GetAwaiter().GetResult();

            queue.SetMatchId(jobId, result.MatchId);
            queue.MarkStored(jobId);
            var retention = new Retention(store).CleanupAfterSuccess(
                result.MatchId, workDir, job.DemoPath, job.InfoPath, ingest.KeepDemo);
            if (retention.Skipped is not null)
            {
                Console.Error.WriteLine(retention.Skipped);
                return 3;
            }

            queue.MarkCleaned(jobId);
            if (job.Source == JobSources.Manual && job.Manual is { UploadDirectory: var uploadId } &&
                ManualUploads.IsValidUploadId(uploadId))
            {
                try
                {
                    var uploadRoot = Path.Combine(ManualUploads.Root(), uploadId);
                    if (Directory.Exists(uploadRoot))
                    {
                        Directory.Delete(uploadRoot, recursive: true);
                    }
                }
                catch (IOException)
                {
                    // Best effort.
                }
            }

            Console.WriteLine($"OK match={result.MatchId} sync={result.SyncStatus} players={result.Counts.Players} rounds={result.Counts.Rounds}");
            return 0;
        }
        catch (Exception ex)
        {
            queue.Fail(jobId, ex.Message, JobStates.Downloaded);
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static PipelineRequest RequestFor(AppSettings settings, IngestSettings ingest, IngestJob job, string workDir)
    {
        if (job.Source == JobSources.Manual && job.Manual is { SelectedSteamId: not null } manual &&
            manual.DemoSha256 is not null)
        {
            var ownerSteam = settings.LocalPlayerSteamId?.ToString(CultureInfo.InvariantCulture);
            var other = ownerSteam is null || manual.SelectedSteamId != ownerSteam;
            return new PipelineRequest
            {
                DemoPath = job.DemoPath,
                WorkDirectory = workDir,
                LogsDirectory = settings.LogsDirectory,
                LocalSteamId = settings.LocalPlayerSteamId,
                MatchId = ManualUploads.MatchId(manual.DemoSha256, manual.SelectedSteamId),
                MouseLogPath = manual.MouseLogPath,
                KeyboardLogPath = manual.KeyboardLogPath,
                // Prefer mouse-log epoch end over browser file mtime (download time) and
                // over MatchTimeUtc (Valve match *start*, not end).
                MatchEndUtc = manual.LogEndUtc ?? manual.FileTimeUtc ?? job.MatchTimeUtc,
                ParsedJsonPath = manual.ParsedJsonPath,
                AnonymizeOthers = ingest.AnonymizeOthers,
                LogRetentionDays = ingest.LogRetentionDays,
                Source = JobSources.Manual,
                Subject = other ? MatchSubjects.Other : MatchSubjects.Owner,
                AnalysedSteamId = manual.SelectedSteamId
            };
        }

        var replay = job.DemoPath is not null ? ReplayFileName.TryParse(job.DemoPath) : null;
        return new PipelineRequest
        {
            DemoPath = job.DemoPath,
            WorkDirectory = workDir,
            LogsDirectory = settings.LogsDirectory,
            LocalSteamId = settings.LocalPlayerSteamId,
            MatchId = job.MatchId,
            ReservationId = job.ReservationId ?? replay?.ReservationId,
            TvPort = replay?.TvPort,
            ShareCodeText = job.ShareCode,
            MatchStartUtc = job.MatchTimeUtc,
            AnonymizeOthers = ingest.AnonymizeOthers,
            LogRetentionDays = ingest.LogRetentionDays,
            Source = job.Source ?? "steam"
        };
    }

    private enum ManualListResult
    {
        Failed,
        AwaitingUser,
        Continue
    }

    /// <summary>
    /// Unpacks the demo, runs the Go parser once, lists players; either waits for the user to pick one or continues when
    /// the uploader's SteamID is in the scoreboard (unless <see cref="ManualJobPayload.ForcePlayerChoice"/>).
    /// </summary>
    private static ManualListResult TryManualParseAndListPlayers(
        JobQueue queue,
        MatchStore store,
        long jobId,
        ref IngestJob job,
        ManualJobPayload payload,
        string workDir)
    {
        string plainDemo;
        try
        {
            plainDemo = ManualUploads.EnsurePlainDemo(job.DemoPath!);
            if (!string.Equals(plainDemo, job.DemoPath, StringComparison.OrdinalIgnoreCase))
            {
                queue.SetDemoPath(jobId, plainDemo);
                job = queue.Get(jobId)!;
            }
        }
        catch (Exception ex)
        {
            queue.Fail(jobId, ex.Message, JobStates.Downloaded);
            return ManualListResult.Failed;
        }

        var parser = new Cs2GoDemoParserService();
        string parsedPath;
        try
        {
            parsedPath = parser.ParseToJsonAsync(plainDemo, workDir, default).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            queue.Fail(jobId, ex.Message, JobStates.Downloaded);
            return ManualListResult.Failed;
        }

        var slim = SlimDemo.ExtractFromFile(parsedPath);
        var analysis = MatchAnalyzer.Analyze(slim, null);
        var sha = ManualUploads.Sha256OfFile(plainDemo);
        payload.DemoSha256 = sha;
        payload.ParsedJsonPath = parsedPath;
        payload.Players = analysis.Players
            .Where(static p => !string.IsNullOrWhiteSpace(p.SteamId))
            .Select(static p => new ManualPlayer(p.SteamId, p.Name, p.Team, p.Kills, p.Deaths))
            .ToList();

        var uploadRoot = Path.Combine(ManualUploads.Root(), payload.UploadDirectory);
        if (Directory.Exists(uploadRoot))
        {
            try
            {
                foreach (var path in Directory.EnumerateFiles(uploadRoot, "*.mll.gz", SearchOption.AllDirectories))
                {
                    if (!ManualUploads.IsInside(uploadRoot, path))
                    {
                        continue;
                    }

                    payload.MouseLogPath = path;
                    break;
                }

                foreach (var path in Directory.EnumerateFiles(uploadRoot, "*.csv.gz", SearchOption.AllDirectories))
                {
                    if (!ManualUploads.IsInside(uploadRoot, path) || !ManualUploads.IsKeyboardLogName(Path.GetFileName(path)))
                    {
                        continue;
                    }

                    payload.KeyboardLogPath = path;
                    break;
                }
            }
            catch
            {
                // Optional logs: ignore discovery errors.
            }
        }

        if (!payload.ForcePlayerChoice &&
            payload.UploaderSteamId is { } up &&
            payload.Players.FirstOrDefault(p => p.SteamId == up) is { } matchUploader)
        {
            var synthetic = ManualUploads.MatchId(sha, up);
            if (store.Exists(synthetic))
            {
                queue.Fail(jobId, "Ten mecz i wybrany gracz są już w bazie.", JobStates.Downloaded);
                return ManualListResult.Failed;
            }

            payload.SelectedSteamId = matchUploader.SteamId;
            payload.SelectedName = matchUploader.Name;
            queue.SetPayload(jobId, payload);
            return ManualListResult.Continue;
        }

        queue.AwaitPlayer(jobId, payload);
        return ManualListResult.AwaitingUser;
    }

    /// <summary>
    /// <c>reprocess --job &lt;id&gt;</c>: runs the pipeline again on the demo of an already imported match (the stored match is
    /// replaced). The demo must still exist; the job state is not touched.
    /// </summary>
    private static int Reprocess(string[] args)
    {
        var (settings, db) = Open();
        if (!long.TryParse(Arg(args, "--job"), NumberStyles.None, CultureInfo.InvariantCulture, out var jobId))
        {
            return Fail("reprocess wymaga --job <id>.");
        }

        var queue = new JobQueue(db);
        var job = queue.Get(jobId);
        if (job is null || job.DemoPath is null || !File.Exists(job.DemoPath))
        {
            return Fail($"Zadanie {jobId} nie istnieje albo jego demo już nie ma na dysku.");
        }

        BackgroundPriority.Enter();
        var workDir = Path.Combine(IngestSettings.DefaultWorkRoot(), $"reprocess-{jobId}");
        try
        {
            var result = new IngestPipeline(new MatchStore(db), step => Console.WriteLine($"  [{step}]"))
                .RunAsync(RequestFor(settings, settings.EffectiveIngest, job, workDir)).GetAwaiter().GetResult();
            Console.WriteLine($"OK match={result.MatchId} sync={result.SyncStatus} players={result.Counts.Players} rounds={result.Counts.Rounds}");
            if (result.SyncDetail is not null)
            {
                Console.WriteLine($"  szczegóły: {result.SyncDetail}");
            }

            return 0;
        }
        finally
        {
            TryDeleteDirectory(workDir);
        }
    }

    private static int Import(string[] args)
    {
        var (settings, db) = Open();
        var ingest = settings.EffectiveIngest;
        var store = new MatchStore(db);
        var demo = Arg(args, "--demo");
        var parsed = Arg(args, "--parsed");
        if (demo is null && parsed is null)
        {
            return Fail("import wymaga --demo <plik> lub --parsed <json>.");
        }

        var steam = Arg(args, "--steam") is { } s ? ulong.Parse(s, CultureInfo.InvariantCulture) : settings.LocalPlayerSteamId;
        var workDir = Path.Combine(IngestSettings.DefaultWorkRoot(), $"import-{DateTime.UtcNow:yyyyMMddHHmmss}");
        var result = new IngestPipeline(store, step => Console.WriteLine($"  [{step}]")).RunAsync(new PipelineRequest
        {
            DemoPath = demo,
            ParsedJsonPath = parsed,
            WorkDirectory = workDir,
            LogsDirectory = settings.LogsDirectory,
            LocalSteamId = steam,
            MatchId = Arg(args, "--match-id") is { } m ? long.Parse(m, CultureInfo.InvariantCulture) : null,
            MatchEndUtc = Arg(args, "--end-utc") is { } e ? DateTimeOffset.Parse(e, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal) : null,
            MouseLogPath = Arg(args, "--mouse"),
            KeyboardLogPath = Arg(args, "--keyboard"),
            ExistingFeaturesPath = Arg(args, "--features"),
            AnonymizeOthers = ingest.AnonymizeOthers,
            LogRetentionDays = 0,
            Source = "import"
        }).GetAwaiter().GetResult();
        TryDeleteDirectory(workDir);
        Console.WriteLine($"OK match={result.MatchId} sync={result.SyncStatus} players={result.Counts.Players} rounds={result.Counts.Rounds} events={result.Counts.Events}");
        return 0;
    }

    /// <summary>
    /// Imports legacy session folders. Folder layout: <c>mouse_log.mll.gz</c> (+ <c>keyboard_log.csv.gz</c>) and either
    /// <c>cs2_demo_parsed*.json</c> or a <c>.dem</c>; an existing <c>cs2_features_*.json</c> is reused as is.
    /// Source files are never deleted.
    /// </summary>
    private static int Migrate(string[] args)
    {
        var dirs = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--dir" && i + 1 < args.Length)
            {
                dirs.Add(args[++i]);
            }
        }

        if (dirs.Count == 0)
        {
            return Fail("migrate wymaga co najmniej jednego --dir <folder sesji>.");
        }

        var dryRun = args.Contains("--dry-run");
        var (settings, db) = Open();
        var store = new MatchStore(db);
        var failures = 0;
        foreach (var dir in dirs)
        {
            var plan = LegacySessions.Plan(dir);
            Console.WriteLine($"{Path.GetFileName(dir)}: {plan.Describe()}");
            if (plan.SkipReason is not null || dryRun)
            {
                continue;
            }

            try
            {
                var workDir = Path.Combine(IngestSettings.DefaultWorkRoot(), $"migrate-{Path.GetFileName(dir)}");
                var known = KnownShareCode(store, settings, plan.DemoPath);
                var result = new IngestPipeline(store, step => Console.WriteLine($"  [{step}]")).RunAsync(new PipelineRequest
                {
                    DemoPath = plan.DemoPath,
                    ParsedJsonPath = plan.ParsedJsonPath,
                    WorkDirectory = workDir,
                    LogsDirectory = dir,
                    LocalSteamId = settings.LocalPlayerSteamId,
                    MatchEndUtc = plan.EndUtc,
                    MatchId = known is null ? null : (long)known.Value.Data.MatchId,
                    ShareCodeText = known?.Code,
                    ReservationId = known?.Data.ReservationId,
                    MouseLogPath = plan.MouseLogPath,
                    KeyboardLogPath = plan.KeyboardLogPath,
                    ExistingFeaturesPath = plan.FeaturesPath,
                    AnonymizeOthers = settings.EffectiveIngest.AnonymizeOthers,
                    LogRetentionDays = 0,
                    Source = "migration:" + Path.GetFileName(dir)
                }).GetAwaiter().GetResult();
                TryDeleteDirectory(workDir);
                Console.WriteLine($"  OK match={result.MatchId} sync={result.SyncStatus} players={result.Counts.Players} rounds={result.Counts.Rounds}");
            }
            catch (Exception ex)
            {
                failures++;
                Console.Error.WriteLine($"  BŁĄD: {ex.Message}");
            }
        }

        return failures == 0 ? 0 : 2;
    }

    /// <summary>
    /// A legacy demo named <c>match730_&lt;reservation&gt;_…</c> belongs to a known share code (database chain or the seed
    /// code) when the reservation ids agree; that yields the real match id instead of a synthetic one.
    /// </summary>
    private static (string Code, ShareCodeData Data)? KnownShareCode(MatchStore store, AppSettings settings, string? demoPath)
    {
        if (demoPath is null || ReplayFileName.TryParse(demoPath) is not { } name)
        {
            return null;
        }

        var candidates = new List<string>();
        if (settings.LocalPlayerSteamId is { } steam &&
            store.GetChain(steam.ToString(CultureInfo.InvariantCulture)) is { } chain)
        {
            candidates.Add(chain);
        }

        candidates.Add(IngestCoordinator.DefaultSeedShareCode);
        foreach (var code in candidates)
        {
            if (ShareCode.TryDecode(code, out var data) &&
                data.ReservationId == name.ReservationId &&
                (ushort)(name.TvPort & 0xFFFF) == data.Token)
            {
                return (ShareCode.Encode(data), data);
            }
        }

        return null;
    }

    private static int Poll()
    {
        var (settings, db) = Open();
        var secrets = new SecretStore();
        var key = secrets.Get(SecretKeys.SteamApiKey);
        var auth = secrets.Get(SecretKeys.AuthCode);
        if (key is null || auth is null || settings.LocalPlayerSteamId is null)
        {
            return Fail("Uzupełnij w ustawieniach ingestu: klucz Web API, Game Authentication Code i SteamID64.");
        }

        var store = new MatchStore(db);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var poller = new ShareCodePoller(store, new JobQueue(db), new SteamWebApi(http));
        var result = poller.PollAsync(key, settings.LocalPlayerSteamId.Value.ToString(CultureInfo.InvariantCulture), auth,
            settings.EffectiveIngest.Mode == IngestMode.Auto).GetAwaiter().GetResult();
        Console.WriteLine($"Status: {result.Status}; nowe mecze: {result.NewJobs.Count}{(result.Message is null ? "" : " - " + result.Message)}");
        foreach (var job in result.NewJobs)
        {
            Console.WriteLine($"  {job.ShareCode} ({job.State})");
        }

        return result.Status is NextCodeStatus.NewCode or NextCodeStatus.NoNewMatch ? 0 : 2;
    }

    private static int Status()
    {
        var (settings, db) = Open();
        var store = new MatchStore(db);
        var queue = new JobQueue(db);
        var secrets = new SecretStore();
        Console.WriteLine($"Baza: {db.Path} (schemat v{db.UserVersion()})");
        Console.WriteLine($"Tryb: {settings.EffectiveIngest.Mode}; keep demo: {settings.EffectiveIngest.KeepDemo}; anonimizacja: {settings.EffectiveIngest.AnonymizeOthers}");
        Console.WriteLine(
            "Sesja GC (demo URL): " +
            (Cs2GcDemoResolver.HasStoredSession(secrets)
                ? "OK (" + secrets.Get(SecretKeys.SteamGcUsername) + ")"
                : "brak — jednorazowo: ingest gc-login / Start-AimDNA -GcLogin (konto CS2, gra zamknięta)"));
        var matches = store.ListMatches();
        Console.WriteLine($"Mecze: {matches.Count}");
        foreach (var m in matches)
        {
            Console.WriteLine($"  {m.Id}  {m.EndedUtc:yyyy-MM-dd HH:mm}  {m.MapName}  {m.ScoreLocal}:{m.ScoreEnemy}  sync={m.SyncStatus}  overall={m.Overall:F1}");
        }

        var jobs = queue.List(includeTerminal: false);
        Console.WriteLine($"Kolejka (aktywne): {jobs.Count}");
        foreach (var job in jobs)
        {
            Console.WriteLine($"  #{job.Id} {job.State}/{job.Step} {job.ShareCode} prób={job.Attempts} {job.LastError}");
        }

        return 0;
    }

    /// <summary>
    /// Interactive Steam login so the tray can resolve share codes → CDN after CS2 closes (main account).
    /// Do not run while CS2 is open on this account.
    /// </summary>
    private static int GcStatus()
    {
        var secrets = new SecretStore();
        if (!Cs2GcDemoResolver.HasStoredSession(secrets))
        {
            Console.WriteLine("brak");
            return 1;
        }

        Console.WriteLine("ok " + secrets.Get(SecretKeys.SteamGcUsername));
        return 0;
    }

    private static int GcLogin(string[] args)
    {
        if (HasFlag(args, "--clear"))
        {
            Cs2GcDemoResolver.ClearSession(new SecretStore());
            Console.WriteLine("Usunięto zapisaną sesję GC.");
            return 0;
        }

        var user = Arg(args, "--user") ?? Arg(args, "--username");
        if (string.IsNullOrWhiteSpace(user))
        {
            return Fail(
                "Użycie: ingest gc-login --user <konto> [--password-stdin | --password-env NAME]\n" +
                "  (hasło nie na argv; Steam Guard w konsoli jeśli Steam poprosi);  ingest gc-login --clear");
        }

        string? password;
        try
        {
            password = ReadGcPassword(args);
        }
        catch (InvalidOperationException ex)
        {
            return Fail(ex.Message);
        }

        if (string.IsNullOrEmpty(password))
        {
            return Fail("Puste hasło.");
        }

        try
        {
            var secrets = new SecretStore();
            var resolver = new Cs2GcDemoResolver();
            Console.WriteLine("Logowanie do Steam (Steam Guard w konsoli, jeśli wymagany)…");
            var (ok, message) = resolver.LoginAndStoreAsync(secrets, user, password).GetAwaiter().GetResult();
            Console.WriteLine(message);
            return ok ? 0 : 2;
        }
        finally
        {
            // Best-effort: drop local reference; GC will collect the string.
            password = null;
        }
    }

    /// <summary>
    /// Password from redirected stdin / named env var (cleared after read), else interactive no-echo prompt.
    /// Never accepted on argv.
    /// </summary>
    private static string? ReadGcPassword(string[] args)
    {
        if (HasFlag(args, "--password-stdin"))
        {
            // One line from redirected stdin (Start-AimDNA / pipes). Do not echo.
            return Console.In.ReadLine();
        }

        var envName = Arg(args, "--password-env");
        if (!string.IsNullOrWhiteSpace(envName))
        {
            var value = Environment.GetEnvironmentVariable(envName);
            try
            {
                Environment.SetEnvironmentVariable(envName, null);
            }
            catch
            {
                // Best effort clear.
            }

            return value;
        }

        Console.Write("Hasło Steam (nie echo): ");
        var typed = ReadPassword();
        Console.WriteLine();
        return typed;
    }

    private static int ResolveDemo(string[] args)
    {
        var share = Arg(args, "--share") ?? Arg(args, "--code");
        if (string.IsNullOrWhiteSpace(share))
        {
            // Fallback: first non-flag arg
            share = args.FirstOrDefault(a => !a.StartsWith("-", StringComparison.Ordinal));
        }

        if (string.IsNullOrWhiteSpace(share))
        {
            return Fail("Użycie: ingest resolve-demo --share CSGO-…");
        }

        var secrets = new SecretStore();
        var creds = Cs2GcDemoResolver.TryReadStored(secrets);
        if (creds is null)
        {
            return Fail("Brak sesji GC. Najpierw: ingest gc-login --user <konto>");
        }

        Console.WriteLine("GC: rozwiązywanie " + share + "…");
        var resolver = new Cs2GcDemoResolver();
        var result = resolver.ResolveShareCodeAsync(share, creds).GetAwaiter().GetResult();
        if (result.NewAccessToken is { Length: > 0 } token &&
            !string.Equals(token, creds.AccessToken, StringComparison.Ordinal))
        {
            Cs2GcDemoResolver.StoreSession(secrets, creds.Username, token);
        }

        if (!result.Ok || result.DemoUrl is null)
        {
            Console.Error.WriteLine(result.Message ?? "Nie udało się rozwiązać URL demo.");
            return 2;
        }

        Console.WriteLine(result.DemoUrl);
        return 0;
    }

    /// <summary>
    /// Resolve share→CDN via GC and download into the job (or a temp folder). Prefer this over steam://.
    /// </summary>
    private static int FetchDemo(string[] args)
    {
        var (settings, db) = Open();
        var queue = new JobQueue(db);
        IngestJob? job = null;
        string? share = Arg(args, "--share") ?? Arg(args, "--code");

        if (Arg(args, "--job") is { } jobText &&
            long.TryParse(jobText, NumberStyles.None, CultureInfo.InvariantCulture, out var jobId))
        {
            job = queue.Get(jobId) ?? throw new ArgumentException($"Brak zadania #{jobId}.");
            share ??= job.ShareCode;
        }

        if (string.IsNullOrWhiteSpace(share))
        {
            return Fail("Użycie: ingest fetch-demo --job <id>  |  ingest fetch-demo --share CSGO-…");
        }

        var secrets = new SecretStore();
        var creds = Cs2GcDemoResolver.TryReadStored(secrets);
        if (creds is null)
        {
            return Fail("Brak sesji GC. Najpierw: ingest gc-login --user <konto>  (Start-AimDNA też to przypomni).");
        }

        Console.WriteLine("GC: rozwiązywanie " + share + "…");
        var resolver = new Cs2GcDemoResolver();
        var resolved = resolver.ResolveShareCodeAsync(share, creds).GetAwaiter().GetResult();
        if (resolved.NewAccessToken is { Length: > 0 } token &&
            !string.Equals(token, creds.AccessToken, StringComparison.Ordinal))
        {
            Cs2GcDemoResolver.StoreSession(secrets, creds.Username, token);
        }

        if (!resolved.Ok || resolved.DemoUrl is null)
        {
            return Fail(resolved.Message ?? "GC nie zwrócił URL demo.");
        }

        Console.WriteLine("URL: " + resolved.DemoUrl);
        if (job is not null)
        {
            queue.SetDemoUrl(job.Id, resolved.DemoUrl, job.MatchTimeUtc);
        }

        var destDir = job is null
            ? Path.Combine(IngestSettings.DefaultWorkRoot(), "fetch-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture))
            : Path.Combine(IngestSettings.DefaultWorkRoot(), $"job-{job.Id}");
        Directory.CreateDirectory(destDir);
        var dest = Path.Combine(destDir, "match.dem");

        Console.WriteLine("Pobieranie CDN → " + dest);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        var dl = new DemoDownloader(http);
        var result = dl.DownloadAsync(resolved.DemoUrl, dest).GetAwaiter().GetResult();
        Console.WriteLine($"OK: {result.DemoPath} ({result.DemoBytes} B, bz2 {result.CompressedBytes} B)");

        if (job is not null)
        {
            queue.AttachDemo(job.Id, result.DemoPath, infoPath: null, job.MatchTimeUtc);
            Console.WriteLine($"Zadanie #{job.Id} → {JobStates.Downloaded} (zatwierdzone: {job.Approved}).");
        }

        return 0;
    }

    private static string ReadPassword()
    {
        var buffer = new System.Text.StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                break;
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (buffer.Length > 0)
                {
                    buffer.Length--;
                }

                continue;
            }

            if (!char.IsControl(key.KeyChar))
            {
                buffer.Append(key.KeyChar);
            }
        }

        return buffer.ToString();
    }

    private static int UiSnapshot(string[] args)
    {
        var output = Arg(args, "--out") ?? throw new ArgumentException("ui-snapshot wymaga --out <png>.");
        ApplicationConfiguration.Initialize();
        IngestSettingsForm.RenderSample(output);
        Console.WriteLine(output);
        return 0;
    }

    private static int TraySnapshot(string[] args)
    {
        var output = Arg(args, "--out") ?? throw new ArgumentException("tray-snapshot wymaga --out <png>.");
        ApplicationConfiguration.Initialize();
        TrayPopupForm.RenderSample(output);
        Console.WriteLine(output);
        return 0;
    }

    /// <summary>
    /// Runs the real coordinator without the tray on isolated data (own settings, secrets and bridge file in <c>--dir</c>),
    /// so the Web onboarding can be tried end to end without touching the user's real setup.
    /// Env: AIMDNA_STEAM_API_BASE redirects Steam Web API calls (e.g. to a local stand-in).
    /// </summary>
    private static int BridgeDemo(string[] args)
    {
        var dir = Arg(args, "--dir") ?? throw new ArgumentException("bridge-demo wymaga --dir <folder>.");
        var pipe = Arg(args, "--pipe") ?? "AimDNA.Demo." + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(dir);
        IngestCoordinator.LogDirectoryOverride = Path.Combine(dir, "log");
        var store = new AppSettingsStore(Path.Combine(dir, "settings.json"));
        if (!File.Exists(Path.Combine(dir, "settings.json")))
        {
            store.Save(new AppSettings
            {
                LogsDirectory = Path.Combine(dir, "logs"),
                Ingest = new IngestSettings { DatabasePath = Path.Combine(dir, "matches.db"), Mode = IngestMode.Notify }
            });
        }

        var infoPath = Path.Combine(dir, "bridge.json");
        ApplicationConfiguration.Initialize();
        using var ui = new Control();
        _ = ui.Handle;
        using var icon = new NotifyIcon();
        using var coordinator = new IngestCoordinator(
            store, icon, ui, () => false, _ => { },
            new SecretStore(Path.Combine(dir, "secrets.bin")),
            http: null,
            apiBaseUrl: Environment.GetEnvironmentVariable("AIMDNA_STEAM_API_BASE"),
            bridgeFactory: handler => new BridgeServer(handler, pipe, null, infoPath));
        coordinator.Start();
        Console.WriteLine($"bridge-demo: {infoPath}");
        Application.Run(new ApplicationContext());
        return 0;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort.
        }
    }
}

/// <summary>Detects what a legacy session folder contains.</summary>
internal static class LegacySessions
{
    internal sealed record SessionPlan(
        string Directory,
        string? DemoPath,
        string? ParsedJsonPath,
        string? MouseLogPath,
        string? KeyboardLogPath,
        string? FeaturesPath,
        DateTimeOffset? EndUtc,
        string? SkipReason)
    {
        public string Describe() => SkipReason is not null
            ? $"pominięto - {SkipReason}"
            : $"demo={(DemoPath is null ? "-" : Path.GetFileName(DemoPath))} parsed={(ParsedJsonPath is null ? "-" : Path.GetFileName(ParsedJsonPath))} " +
              $"mysz={(MouseLogPath is null ? "-" : "tak")} features={(FeaturesPath is null ? "przeliczone" : Path.GetFileName(FeaturesPath))}";
    }

    internal static SessionPlan Plan(string dir)
    {
        if (!System.IO.Directory.Exists(dir))
        {
            return new SessionPlan(dir, null, null, null, null, null, null, "folder nie istnieje");
        }

        string? Newest(string pattern) => System.IO.Directory.EnumerateFiles(dir, pattern)
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();

        var demo = Newest("*.dem");
        var parsed = Newest("cs2_demo_parsed*.json");
        var features = Newest("cs2_features_*.json");
        var mouse = Newest("mouse_log*.mll.gz");
        var keyboard = Newest("keyboard_log*.csv.gz");

        if (demo is null && parsed is null)
        {
            return new SessionPlan(dir, null, null, mouse, keyboard, features, null, "brak .dem i sparsowanego JSON (nie da się odtworzyć meczu)");
        }

        DateTimeOffset? end = null;
        if (mouse is not null)
        {
            try
            {
                var bounds = Cs2FusionService.ReadMouseSessionBounds(mouse);
                if (bounds.EpochEndMs is { } e)
                {
                    end = DateTimeOffset.FromUnixTimeMilliseconds(e);
                }
            }
            catch
            {
                // Unreadable log: end time falls back to the demo file time.
            }
        }

        end ??= new DateTimeOffset(File.GetLastWriteTimeUtc((demo ?? parsed)!), TimeSpan.Zero);
        return new SessionPlan(dir, demo, parsed, mouse, keyboard, features, end, null);
    }
}

internal static class BackgroundPriority
{
    private const uint ProcessModeBackgroundBegin = 0x00100000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetPriorityClass(nint handle, uint priorityClass);

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    /// <summary>IDLE priority plus low-priority I/O and memory for this (worker) process and its children.</summary>
    public static void Enter()
    {
        try
        {
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            self.PriorityClass = System.Diagnostics.ProcessPriorityClass.Idle;
            SetPriorityClass(GetCurrentProcess(), ProcessModeBackgroundBegin);
        }
        catch
        {
            // Priority is an optimisation, never a reason to fail the job.
        }
    }
}
