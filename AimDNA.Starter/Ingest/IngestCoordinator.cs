using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AimDNA.Ingest;

namespace AimDNA.Starter;

/// <summary>
/// Tray-side orchestration of the automatic match import: polls Steam for new share codes, locates or downloads
/// the demo, starts the IDLE-priority worker process and tells the user (balloon) when statistics are ready.
/// Everything here is light; parsing and feature extraction happen only in the child process.
/// </summary>
internal sealed partial class IngestCoordinator : IIngestActions, IBridgeHandler, IDisposable
{
    public const string DefaultSeedShareCode = "CSGO-qvw6W-pcSuz-UVyRA-4rNyA-UqTiA";

    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(15);
    private static readonly Regex MatchLine = new(@"match=(-?\d+)", RegexOptions.Compiled);

    private readonly AppSettingsStore _settingsStore;
    private readonly NotifyIcon _icon;
    private readonly Control _ui;
    private readonly Func<bool> _inMatch;
    private readonly Action<ulong?> _steamIdChanged;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ReplayScanner _scanner = new();
    private readonly SecretStore _secrets;
    private readonly HttpClient _http;
    private readonly string? _apiBaseUrl;
    private readonly Func<IBridgeHandler, BridgeServer>? _bridgeFactory;
    private readonly HttpClient _downloadHttp = new() { Timeout = TimeSpan.FromMinutes(30) };
    private readonly HashSet<long> _downloading = [];
    private readonly HashSet<long> _resolving = [];
    private readonly List<DateTimeOffset> _extraPolls = [];
    private readonly Cs2GcDemoResolver _gcResolver = new();
    private DateTimeOffset _nextGcWarnUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _nextGcWaitLogUtc = DateTimeOffset.MinValue;
    private bool? _cs2WasRunning;

    private IngestDb? _db;
    private string? _dbPath;
    private MatchStore? _store;
    private JobQueue? _queue;
    private Retention? _retention;

    private Process? _worker;
    private long _workerJobId;
    private readonly StringBuilder _workerOut = new();
    private readonly StringBuilder _workerErr = new();

    private DateTimeOffset _nextPoll = DateTimeOffset.MinValue;
    private DateTimeOffset _lastMaintenance = DateTimeOffset.MinValue;
    private DateTimeOffset? _lastPollUtc;
    private string _lastPollMessage = "jeszcze nie sprawdzano";
    private NextCodeStatus? _lastWarnedStatus;
    private Action? _balloonAction;
    private DateTime _balloonActionUntil = DateTime.MinValue;
    private bool _started;
    private bool _disposed;
    private BridgeServer? _bridge;

    public IngestCoordinator(
        AppSettingsStore settingsStore,
        NotifyIcon icon,
        Control ui,
        Func<bool> inMatch,
        Action<ulong?> steamIdChanged,
        SecretStore? secrets = null,
        HttpClient? http = null,
        string? apiBaseUrl = null,
        Func<IBridgeHandler, BridgeServer>? bridgeFactory = null,
        SetupSettingsService? setup = null)
    {
        Setup = setup ?? new SetupSettingsService(settingsStore);
        Setup.SteamLink = SteamLinkFor;
        _apiBaseUrl = apiBaseUrl;
        _bridgeFactory = bridgeFactory;
        _secrets = secrets ?? new SecretStore();
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _settingsStore = settingsStore;
        _icon = icon;
        _ui = ui;
        _inMatch = inMatch;
        _steamIdChanged = steamIdChanged;
        _timer = new System.Windows.Forms.Timer { Interval = (int)TickInterval.TotalMilliseconds };
        _timer.Tick += async (_, _) => await TickAsync();
        _icon.BalloonTipClicked += OnBalloonClicked;
        _icon.BalloonTipClosed += (_, _) => _balloonAction = null;
    }

    public void Start()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        try
        {
            var ingest = _settingsStore.Load().EffectiveIngest;
            EnsureDb(ingest);
            var recovered = _queue!.RecoverInterrupted();
            if (recovered > 0)
            {
                Log($"Przywrócono {recovered} przerwanych zadań.");
            }
        }
        catch (Exception ex)
        {
            Log("Start: " + ex.Message);
        }

        _timer.Start();
        StartBridge();
    }

    private void StartBridge()
    {
        try
        {
            _bridge = _bridgeFactory?.Invoke(this) ?? new BridgeServer(this);
            _bridge.Start();
            Log($"Kanał lokalny dla strony Web: potok {_bridge.PipeName}.");
        }
        catch (Exception ex)
        {
            _bridge?.Dispose();
            _bridge = null;
            Log("Kanał lokalny dla strony Web nie wystartował: " + ex.Message);
        }
    }

    /// <summary>Game Status Integration reported the end of a match: poll Steam a few times (its list lags).</summary>
    public void OnMatchEnded()
    {
        var now = DateTimeOffset.UtcNow;
        lock (_extraPolls)
        {
            _extraPolls.Clear();
            foreach (var delay in IngestPolicies.PostMatchPollDelays)
            {
                _extraPolls.Add(now + delay);
            }
        }

        Log("Koniec meczu (GSI) - zaplanowano dodatkowe sprawdzenia Steam.");
    }

    private async Task TickAsync()
    {
        if (_disposed || !_gate.Wait(0))
        {
            return;
        }

        try
        {
            var app = _settingsStore.Load();
            var ingest = app.EffectiveIngest;
            EnsureDb(ingest);
            var now = DateTimeOffset.UtcNow;
            var cs2 = IsCs2Running();
            var inMatch = _inMatch();
            var cs2JustClosed = _cs2WasRunning == true && !cs2;
            _cs2WasRunning = cs2;

            if (ingest.Mode != IngestMode.Off)
            {
                if (PollDue(now, ingest))
                {
                    await PollAsync(app, ingest, now);
                }

                ScanReplays(ingest, now);
                if (cs2JustClosed)
                {
                    OnCs2ClosedForDemoDownload(now);
                }

                await ResolveDemoUrlsViaGcAsync(now, cs2, inMatch).ConfigureAwait(false);
                StartDirectDownloads(now);
                NudgeGcSetupIfNeeded(now, cs2, inMatch);
                NotifyDiscovered(ingest);
            }

            ManageWorker(ingest, cs2, inMatch);
            MaybeNotifyWeeklyReport(now, cs2 || inMatch);

            if (ingest.Mode != IngestMode.Off && now - _lastMaintenance > TimeSpan.FromHours(1))
            {
                _lastMaintenance = now;
                Maintain(ingest);
            }
        }
        catch (Exception ex)
        {
            Log("Tick: " + ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool PollDue(DateTimeOffset now, IngestSettings ingest)
    {
        var due = now >= _nextPoll;
        lock (_extraPolls)
        {
            var extra = _extraPolls.RemoveAll(t => t <= now) > 0;
            due |= extra;
        }

        return due;
    }

    private async Task PollAsync(AppSettings app, IngestSettings ingest, DateTimeOffset now)
    {
        _nextPoll = now + TimeSpan.FromMinutes(Math.Max(1, ingest.PollMinutes));
        var key = _secrets.Get(SecretKeys.SteamApiKey);
        var auth = _secrets.Get(SecretKeys.AuthCode);
        if (key is null || auth is null || app.LocalPlayerSteamId is not { } steam)
        {
            _lastPollMessage = "brak klucza Web API, kodu uwierzytelniającego lub SteamID64";
            return;
        }

        var steamText = steam.ToString(CultureInfo.InvariantCulture);
        var poller = new ShareCodePoller(_store!, _queue!, Api());
        PollResult result;
        try
        {
            result = await poller.PollAsync(key, steamText, auth, ingest.Mode == IngestMode.Auto);
        }
        catch (Exception ex)
        {
            _lastPollMessage = "błąd: " + ex.GetType().Name;
            return;
        }

        _lastPollUtc = now;
        _lastPollMessage = result.Status switch
        {
            NextCodeStatus.NewCode => $"nowe mecze: {result.NewJobs.Count}",
            NextCodeStatus.NoNewMatch => "brak nowych meczów",
            _ => result.Message ?? result.Status.ToString()
        };

        switch (result.Status)
        {
            case NextCodeStatus.Unauthorized or NextCodeStatus.BadKnownCode:
                _nextPoll = now + TimeSpan.FromMinutes(30);
                if (_lastWarnedStatus != result.Status)
                {
                    _lastWarnedStatus = result.Status;
                    Balloon($"{AppBranding.Name} - import meczów", result.Message ?? "Steam odrzucił zapytanie.", ToolTipIcon.Warning, OpenSettingsFromBalloon);
                }

                break;
            case NextCodeStatus.RateLimited:
                _nextPoll = now + TimeSpan.FromMinutes(15);
                break;
            default:
                _lastWarnedStatus = null;
                break;
        }

        if (result.NewJobs.Count > 0)
        {
            Log($"Steam: {result.NewJobs.Count} nowych meczów ({string.Join(", ", result.NewJobs.Select(j => j.ShareCode))}).");
        }
    }

    private void ScanReplays(IngestSettings ingest, DateTimeOffset now)
    {
        var dir = !string.IsNullOrWhiteSpace(ingest.ReplaysDirectory) ? ingest.ReplaysDirectory! : SteamLocator.FindReplaysDirectory();
        if (dir is null || !Directory.Exists(dir))
        {
            return;
        }

        var entries = _scanner.Scan(dir);
        if (entries.Count == 0)
        {
            return;
        }

        var jobs = _queue!.List();
        foreach (var entry in entries)
        {
            var job = jobs.FirstOrDefault(j => ReplayMatcher.Matches(j, entry));
            if (job is not null)
            {
                if (JobStates.IsTerminal(job.State) || job.State is JobStates.Processing or JobStates.Stored)
                {
                    continue;
                }

                if (entry.Info?.DemoUrl is { } url && job.DemoUrl is null)
                {
                    _queue.SetDemoUrl(job.Id, url, entry.Info.MatchTimeUtc);
                }

                if (entry.DemoComplete && entry.DemoPath is not null && job.DemoPath is null &&
                    job.State is JobStates.Discovered or JobStates.DemoPending or JobStates.Downloading)
                {
                    _queue.AttachDemo(job.Id, entry.DemoPath, entry.InfoPath, entry.Info?.MatchTimeUtc);
                    Log($"Demo w folderze replays dopasowane do zadania #{job.Id}.");
                }

                continue;
            }

            if (!entry.DemoComplete || entry.DemoPath is null)
            {
                continue;
            }

            if (jobs.Any(j => string.Equals(j.DemoPath, entry.DemoPath, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (entry.Info is { MatchId: > 0 } info && _store!.Exists((long)info.MatchId))
            {
                continue;
            }

            if (!IngestPolicies.IsRecentEnoughToImport(File.GetLastWriteTimeUtc(entry.DemoPath), now))
            {
                continue;
            }

            var (created, wasCreated) = _queue.EnqueueReplay(
                entry.Info, entry.Name, entry.DemoPath, entry.InfoPath, approved: ingest.Mode == IngestMode.Auto);
            if (wasCreated)
            {
                Log($"Nowe demo w replays: {Path.GetFileName(entry.DemoPath)} (zadanie #{created.Id}).");
                jobs = _queue.List();
            }
        }
    }

    /// <summary>
    /// Share codes from Game Auth Code do not contain the CDN URL. Resolve via a short SteamKit GC session on the
    /// player's main account <em>after CS2 has closed</em> (one GC session per account), then download from CDN.
    /// </summary>
    private async Task ResolveDemoUrlsViaGcAsync(DateTimeOffset now, bool cs2Running, bool inMatch)
    {
        var creds = Cs2GcDemoResolver.TryReadStored(_secrets);
        if (creds is null)
        {
            // Setup nudge lives in NudgeGcSetupIfNeeded (balloon + NeedsManual).
            return;
        }

        // Main account: CS2 and AimDNA cannot hold the GC at once — wait until the game exits.
        if (cs2Running || inMatch)
        {
            if (now >= _nextGcWaitLogUtc &&
                _queue!.InState(JobStates.DemoPending).Any(j => j.Approved && j.ShareCode is not null && j.DemoUrl is null))
            {
                _nextGcWaitLogUtc = now.AddMinutes(30);
                Log("CS2 działa — demo z CDN pobiorę automatycznie zaraz po zamknięciu gry (GC na Twoim koncie).");
            }

            return;
        }

        foreach (var job in _queue!.InState(JobStates.DemoPending)
                     .Where(j => j.Approved && j.ShareCode is not null && j.DemoUrl is null && j.NextTryUtc <= now)
                     .OrderByDescending(j => j.Id)
                     .Take(3)
                     .ToList())
        {
            lock (_resolving)
            {
                if (!_resolving.Add(job.Id))
                {
                    continue;
                }
            }

            try
            {
                Log($"GC: rozwiązywanie URL demo dla zadania #{job.Id}…");
                var result = await _gcResolver.ResolveShareCodeAsync(job.ShareCode!, creds).ConfigureAwait(false);
                if (result.NewAccessToken is { Length: > 0 } token &&
                    !string.Equals(token, creds.AccessToken, StringComparison.Ordinal))
                {
                    Cs2GcDemoResolver.StoreSession(_secrets, creds.Username, token);
                    creds = creds with { AccessToken = token };
                }

                if (result is { Ok: true, DemoUrl: not null })
                {
                    _queue.SetDemoUrl(job.Id, result.DemoUrl, job.MatchTimeUtc);
                    Log($"GC: URL demo dla #{job.Id} OK.");
                }
                else
                {
                    _queue.Fail(job.Id, result.Message ?? "GC: brak URL demo.", JobStates.DemoPending);
                    Log($"GC: zadanie #{job.Id}: {result.Message}");
                }
            }
            catch (Exception ex)
            {
                _queue.Fail(job.Id, "GC: " + ex.Message, JobStates.DemoPending);
                Log($"GC: zadanie #{job.Id}: {ex.Message}");
            }
            finally
            {
                lock (_resolving)
                {
                    _resolving.Remove(job.Id);
                }
            }
        }
    }

    private void StartDirectDownloads(DateTimeOffset now)
    {
        foreach (var job in _queue!.InState(JobStates.DemoPending))
        {
            if (job.DemoUrl is null || job.DemoPath is not null || !job.Approved ||
                job.NextTryUtc > now || !DemoDownloader.IsAllowedUrl(job.DemoUrl))
            {
                continue;
            }

            lock (_downloading)
            {
                if (!_downloading.Add(job.Id))
                {
                    continue;
                }
            }

            _queue.BeginDownload(job.Id);
            _ = Task.Run(() => DownloadAsync(job));
        }
    }

    private async Task DownloadAsync(IngestJob job)
    {
        var queue = _queue!;
        try
        {
            var destination = Path.Combine(IngestSettings.DefaultWorkRoot(), "downloads", $"job-{job.Id}.dem");
            var result = await new DemoDownloader(_downloadHttp).DownloadAsync(job.DemoUrl!, destination);
            queue.AttachDemo(job.Id, result.DemoPath, job.InfoPath, job.MatchTimeUtc);
            Log($"Pobrano demo zadania #{job.Id} ({result.DemoBytes / 1024 / 1024} MB, md5 {(result.Md5Verified ? "ok" : "niezweryfikowane")}).");
        }
        catch (DemoGoneException ex)
        {
            queue.MarkExpired(job.Id, ex.Message);
        }
        catch (Exception ex)
        {
            queue.Fail(job.Id, ex.Message, JobStates.DemoPending);
            Log($"Pobieranie #{job.Id}: {ex.Message}");
        }
        finally
        {
            lock (_downloading)
            {
                _downloading.Remove(job.Id);
            }
        }
    }

    private void OnCs2ClosedForDemoDownload(DateTimeOffset now)
    {
        if (!Cs2GcDemoResolver.HasStoredSession(_secrets))
        {
            return;
        }

        var pending = _queue!.InState(JobStates.DemoPending)
            .Count(j => j.Approved && j.ShareCode is not null && j.DemoUrl is null);
        if (pending == 0)
        {
            return;
        }

        _nextGcWaitLogUtc = DateTimeOffset.MinValue;
        Log($"CS2 zamknięte — rozwiązuję URL demo (GC, konto główne), zadań: {pending}.");
        Balloon(
            $"{AppBranding.Name} - pobieranie dema",
            pending == 1
                ? "Gra zamknięta. Pobieram demo ostatniego meczu z CDN Valve…"
                : $"Gra zamknięta. Pobieram {pending} dema z CDN Valve…",
            ToolTipIcon.Info);
    }

    /// <summary>
    /// Product path is main-account GC after CS2 closes — do not open steam:// (that keeps the game up and blocks GC).
    /// Nudge one-time <c>gc-login</c> when the session is missing; console command remains a last-resort balloon.
    /// </summary>
    private void NudgeGcSetupIfNeeded(DateTimeOffset now, bool cs2, bool inMatch)
    {
        if (Cs2GcDemoResolver.HasStoredSession(_secrets))
        {
            return;
        }

        var pending = _queue!.InState(JobStates.DemoPending)
            .Where(j => j.ShareCode is not null && j.DemoUrl is null)
            .ToList();
        if (pending.Count == 0)
        {
            return;
        }

        if (now < _nextGcWarnUtc)
        {
            return;
        }

        _nextGcWarnUtc = now.AddHours(6);
        foreach (var job in pending.Where(j => !j.NeedsManual))
        {
            _queue.SetNeedsManual(job.Id, true);
        }

        var hint = cs2 || inMatch
            ? "Zamknij CS2, potem jednorazowo: Start-AimDNA.bat -GcLogin (to samo konto co gra)."
            : "Jednorazowo: Start-AimDNA.bat -GcLogin na koncie CS2 (gdy gra zamknięta) — potem dema same po wyjściu z gry.";
        Log(hint);
        Balloon(
            $"{AppBranding.Name} - sesja GC",
            hint + " Kliknij, by skopiować awaryjne csgo_download_match.",
            ToolTipIcon.Info,
            () => DownloadInCs2());
    }

    private void NotifyDiscovered(IngestSettings ingest)
    {
        if (ingest.Mode != IngestMode.Notify)
        {
            return;
        }

        var fresh = _queue!.InState(JobStates.Discovered).Where(j => !j.Notified).ToList();
        if (fresh.Count == 0)
        {
            return;
        }

        foreach (var job in fresh)
        {
            _queue.MarkNotified(job.Id);
        }

        Balloon(
            "Niezły mecz, sprawdź statystyki!",
            fresh.Count == 1 ? "Kliknij, aby pobrać demo i przeliczyć statystyki." : $"Kliknij, aby przetworzyć {fresh.Count} nowe mecze.",
            ToolTipIcon.Info,
            () =>
            {
                var count = _queue.ApproveAllDiscovered();
                Log($"Zatwierdzono {count} meczów z powiadomienia.");
                _ = TickAsync();
            });
    }

    private void ManageWorker(IngestSettings ingest, bool cs2, bool inMatch)
    {
        if (_worker is not null)
        {
            if (!_worker.HasExited)
            {
                return;
            }

            FinishWorker(ingest);
        }

        var job = _queue!.PeekNextApprovedDownloaded();
        if (!IngestPolicies.CanStartWorker(ingest, cs2, inMatch, job))
        {
            return;
        }

        job = _queue.ClaimForProcessing();
        if (job is null)
        {
            return;
        }

        try
        {
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Nie znaleziono pliku wykonywalnego aplikacji.");
            var info = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            info.ArgumentList.Add("ingest");
            info.ArgumentList.Add("run");
            info.ArgumentList.Add("--job");
            info.ArgumentList.Add(job.Id.ToString(CultureInfo.InvariantCulture));

            _workerOut.Clear();
            _workerErr.Clear();
            var process = new Process { StartInfo = info };
            process.OutputDataReceived += (_, e) => Append(_workerOut, e.Data);
            process.ErrorDataReceived += (_, e) => Append(_workerErr, e.Data);
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            try
            {
                process.PriorityClass = ProcessPriorityClass.Idle;
            }
            catch
            {
                // The worker also lowers its own priority.
            }

            _worker = process;
            _workerJobId = job.Id;
            Log($"Start przetwarzania zadania #{job.Id}.");
        }
        catch (Exception ex)
        {
            _queue.Fail(job.Id, "Nie udało się uruchomić procesu roboczego: " + ex.Message, JobStates.Downloaded);
            Log("Worker: " + ex.Message);
        }
    }

    private static void Append(StringBuilder builder, string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (builder)
        {
            if (builder.Length < 8000)
            {
                builder.AppendLine(line);
            }
        }
    }

    private void FinishWorker(IngestSettings ingest)
    {
        var worker = _worker!;
        var jobId = _workerJobId;
        _worker = null;
        int exit;
        try
        {
            worker.WaitForExit(2000);
            exit = worker.ExitCode;
        }
        catch
        {
            exit = -1;
        }
        finally
        {
            worker.Dispose();
        }

        string output;
        string error;
        lock (_workerOut)
        {
            output = _workerOut.ToString();
        }

        lock (_workerErr)
        {
            error = _workerErr.ToString().Trim();
        }

        var job = _queue!.Get(jobId);
        if (job is null)
        {
            return;
        }

        if (job.State == JobStates.Processing)
        {
            if (exit == 0 && output.Contains("awaiting_player", StringComparison.OrdinalIgnoreCase))
            {
                job = _queue.Get(jobId) ?? job;
            }
            else
            {
                var reason = string.IsNullOrWhiteSpace(error)
                    ? $"Proces roboczy zakończył się kodem {exit}."
                    : error.Split('\n').Last().Trim();
                job = _queue.Fail(jobId, reason, JobStates.Downloaded);
            }
        }

        if (job.State is JobStates.Stored or JobStates.Cleaned)
        {
            var matchId = MatchLine.Match(output) is { Success: true } m
                ? long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)
                : job.MatchId;
            Log($"Zadanie #{jobId} zapisane w bazie (mecz {matchId}).");
            var url = matchId is { } id ? ingest.MatchUrl(id) : ingest.DashboardUrl;
            Balloon($"{AppBranding.Name} - statystyki gotowe", "Kliknij, aby otworzyć mecz w dashboardzie.", ToolTipIcon.Info,
                () => OpenUrl(url, ingest));
        }
        else if (job.State == JobStates.Failed)
        {
            Balloon($"{AppBranding.Name} - import meczu nie powiódł się", Shorten(job.LastError ?? "nieznany błąd"), ToolTipIcon.Warning, OpenSettingsFromBalloon);
        }
        else
        {
            Log($"Zadanie #{jobId}: {job.LastError} (kolejna próba: {job.NextTryUtc:HH:mm}).");
        }
    }

    private void Maintain(IngestSettings ingest)
    {
        try
        {
            _queue!.ExpireStale(IngestPolicies.MaxDemoAge);
            _retention!.PurgeExpiredLogs();
            _retention.PurgeFailedDemos(_queue.List(), ingest.FailedDemoRetentionDays);
        }
        catch (Exception ex)
        {
            Log("Konserwacja: " + ex.Message);
        }
    }

    private void EnsureDb(IngestSettings ingest)
    {
        var path = ingest.EffectiveDatabasePath();
        if (_db is not null && string.Equals(_dbPath, path, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _db = IngestDb.OpenReadWrite(path);
        _dbPath = path;
        _store = new MatchStore(_db);
        _queue = new JobQueue(_db);
        _retention = new Retention(_store);
    }

    private static bool IsCs2Running()
    {
        var processes = Process.GetProcessesByName("cs2");
        try
        {
            return processes.Length > 0;
        }
        finally
        {
            foreach (var p in processes)
            {
                p.Dispose();
            }
        }
    }

    private static void LaunchSteamUrl(string shareCode)
    {
        try
        {
            Process.Start(new ProcessStartInfo(ShareCode.SteamUrl(shareCode)) { UseShellExecute = true });
        }
        catch
        {
            // Steam not installed or protocol handler missing: the manual fallback covers it.
        }
    }

    private void Balloon(string title, string text, ToolTipIcon icon, Action? onClick = null)
    {
        void Show()
        {
            _balloonAction = onClick;
            _balloonActionUntil = DateTime.UtcNow.AddSeconds(45);
            _icon.ShowBalloonTip(8000, title, text, icon);
        }

        if (_ui.InvokeRequired)
        {
            _ui.BeginInvoke(Show);
        }
        else
        {
            Show();
        }
    }

    private void OnBalloonClicked(object? sender, EventArgs e)
    {
        var action = _balloonAction;
        _balloonAction = null;
        if (action is not null && DateTime.UtcNow <= _balloonActionUntil)
        {
            action();
        }
    }

    private void OpenSettingsFromBalloon() => ShowSettings(null);

    private static string Shorten(string text) => text.Length <= 220 ? text : text[..220] + "…";

    private void OpenUrl(string url, IngestSettings ingest)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                if (!await IsReachableAsync(ingest.DashboardUrl))
                {
                    var launch = ResolveDashboardLaunchCommand(ingest);
                    if (!string.IsNullOrWhiteSpace(launch))
                    {
                        StartDashboard(launch);
                        for (var i = 0; i < 30 && !await IsReachableAsync(ingest.DashboardUrl); i++)
                        {
                            await Task.Delay(1000);
                        }
                    }
                }

                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log("Otwieranie dashboardu: " + ex.Message);
            }
        });
    }

    /// <summary>
    /// Settings override, else sibling <c>AimDNA.Starter.Web</c> via <c>dotnet run</c>
    /// (Downloads\AimDNA layout), else null.
    /// </summary>
    internal static string? ResolveDashboardLaunchCommand(IngestSettings ingest)
    {
        if (!string.IsNullOrWhiteSpace(ingest.DashboardLaunchCommand))
        {
            return ingest.DashboardLaunchCommand;
        }

        foreach (var candidate in DashboardWebProjectCandidates())
        {
            if (!File.Exists(candidate))
            {
                continue;
            }

            var dotnet = Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } root
                ? Path.Combine(root, "dotnet.exe")
                : "dotnet";
            if (!string.Equals(dotnet, "dotnet", StringComparison.OrdinalIgnoreCase) && !File.Exists(dotnet))
            {
                dotnet = "dotnet";
            }

            var urls = string.IsNullOrWhiteSpace(ingest.DashboardUrl) ? "http://localhost:5013" : ingest.DashboardUrl.Trim();
            return $"\"{dotnet}\" run --project \"{candidate}\" --no-launch-profile --urls {urls}";
        }

        return null;
    }

    private static IEnumerable<string> DashboardWebProjectCandidates()
    {
        // bin/Debug|Release/netX-windows → 4×.. = repo root, sibling AimDNA.Starter.Web
        var fromBase = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "AimDNA.Starter.Web", "AimDNA.Starter.Web.csproj"));
        yield return fromBase;

        // publish\logger-only → 2×.. = AimDNA.Starter → sibling Web
        var fromPublish = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "AimDNA.Starter.Web", "AimDNA.Starter.Web.csproj"));
        yield return fromPublish;

        var downloads = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads", "AimDNA", "AimDNA.Starter.Web", "AimDNA.Starter.Web.csproj");
        yield return downloads;
    }

    private async Task<bool> IsReachableAsync(string url)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void StartDashboard(string command)
    {
        var trimmed = command.Trim();
        string file;
        string args = "";
        if (trimmed.StartsWith('"'))
        {
            var end = trimmed.IndexOf('"', 1);
            file = trimmed[1..end];
            args = trimmed[(end + 1)..].Trim();
        }
        else
        {
            var space = trimmed.IndexOf(' ');
            file = space < 0 ? trimmed : trimmed[..space];
            args = space < 0 ? "" : trimmed[(space + 1)..].Trim();
        }

        var workDir = Path.GetDirectoryName(file);
        // For `dotnet run --project <csproj>`, prefer the Web project folder as cwd.
        var projectFlag = args.IndexOf("--project", StringComparison.OrdinalIgnoreCase);
        if (projectFlag >= 0)
        {
            var after = args[(projectFlag + "--project".Length)..].Trim();
            var projPath = after.StartsWith('"')
                ? after[1..after.IndexOf('"', 1)]
                : after.Split(' ', 2)[0];
            var projDir = Path.GetDirectoryName(projPath.Trim('"'));
            if (!string.IsNullOrWhiteSpace(projDir) && Directory.Exists(projDir))
            {
                workDir = projDir;
            }
        }

        Process.Start(new ProcessStartInfo(file, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = string.IsNullOrWhiteSpace(workDir) ? Environment.CurrentDirectory : workDir
        });
    }

    public void ShowSettings(IWin32Window? owner)
    {
        var app = _settingsStore.Load();
        var ingest = app.EffectiveIngest;
        string? lastCode = null;
        try
        {
            EnsureDb(ingest);
            lastCode = app.LocalPlayerSteamId is { } sid ? _store!.GetChain(sid.ToString(CultureInfo.InvariantCulture)) : null;
        }
        catch (Exception ex)
        {
            Log("Ustawienia: " + ex.Message);
        }

        using var form = new IngestSettingsForm(
            ingest,
            app.LocalPlayerSteamId,
            lastCode ?? DefaultSeedShareCode,
            _secrets.Get(SecretKeys.SteamApiKey) is not null,
            _secrets.Get(SecretKeys.AuthCode) is not null,
            SteamLocator.FindReplaysDirectory(),
            this);
        if (form.ShowDialog(owner) == DialogResult.OK)
        {
            Apply(form.Result(), lastCode ?? DefaultSeedShareCode);
        }
    }

    private void Apply(IngestSettingsResult result, string? shownShareCode)
    {
        var app = _settingsStore.Load();
        var previousSteam = app.LocalPlayerSteamId;
        var changedHere = result.ClearSteamData ||
                          result.ApiKey is not null ||
                          result.AuthCode is not null ||
                          (result.SteamId is not null && result.SteamId != previousSteam) ||
                          (result.LastShareCode is not null && result.LastShareCode != shownShareCode);
        if (changedHere)
        {
            result.Settings.ConfiguredVia = result.ClearSteamData ? null : "tray";
            result.Settings.ConfiguredUtc = result.ClearSteamData ? null : DateTimeOffset.UtcNow;
            result.Settings.ConfiguredName = null;
        }

        app.Ingest = result.Settings;
        app.LocalPlayerSteamId = result.SteamId ?? previousSteam;
        _settingsStore.Save(app);
        _steamIdChanged(app.LocalPlayerSteamId);

        if (result.ClearSteamData)
        {
            _secrets.Clear();
            try
            {
                EnsureDb(result.Settings);
                foreach (var id in new[] { previousSteam, app.LocalPlayerSteamId }.Where(i => i is not null).Distinct())
                {
                    _store!.DeleteChain(id!.Value.ToString(CultureInfo.InvariantCulture));
                }
            }
            catch (Exception ex)
            {
                Log("Czyszczenie danych Steam: " + ex.Message);
            }

            Balloon($"{AppBranding.Name} - import meczów", "Usunięto klucz, Game Auth Code, sesję GC i ostatni share code.", ToolTipIcon.Info);
            return;
        }

        if (result.ApiKey is not null)
        {
            _secrets.Set(SecretKeys.SteamApiKey, result.ApiKey);
        }

        if (result.AuthCode is not null)
        {
            _secrets.Set(SecretKeys.AuthCode, result.AuthCode);
        }

        if (result.Settings.Mode != IngestMode.Off)
        {
            try
            {
                EnsureDb(result.Settings);
                if (result.LastShareCode is not null && app.LocalPlayerSteamId is { } steam)
                {
                    _store!.SetChain(steam.ToString(CultureInfo.InvariantCulture), result.LastShareCode);
                }

                if (result.Settings.Mode == IngestMode.Auto)
                {
                    _queue!.ApproveAllDiscovered();
                }
            }
            catch (Exception ex)
            {
                Log("Zapis ustawień importu: " + ex.Message);
            }
        }

        _nextPoll = DateTimeOffset.MinValue;
        _lastWarnedStatus = null;
        Balloon($"{AppBranding.Name} - import meczów", "Zapisano ustawienia.", ToolTipIcon.Info);
    }

    public async Task<string> CheckNowAsync(IngestSettingsResult pending)
    {
        var app = _settingsStore.Load();
        var key = pending.ApiKey ?? _secrets.Get(SecretKeys.SteamApiKey);
        var auth = pending.AuthCode ?? _secrets.Get(SecretKeys.AuthCode);
        var steam = pending.SteamId ?? app.LocalPlayerSteamId;
        var code = pending.LastShareCode;
        if (code is null && steam is { } sid)
        {
            try
            {
                EnsureDb(app.EffectiveIngest);
                code = _store!.GetChain(sid.ToString(CultureInfo.InvariantCulture));
            }
            catch
            {
                code = null;
            }
        }

        if (key is null || auth is null || steam is null || code is null)
        {
            return "Uzupełnij klucz Web API, Game Authentication Code, SteamID64 i ostatni share code.";
        }

        var result = await Api().GetNextMatchSharingCodeAsync(
            key, steam.Value.ToString(CultureInfo.InvariantCulture), auth, code);
        return DescribeCheck(result, "po kliknięciu „Zapisz” trafi do kolejki");
    }

    private static string DescribeCheck(NextCodeResult result, string newMatchHint) => result.Status switch
    {
        NextCodeStatus.NoNewMatch => "Połączenie działa. Po tym kodzie nie ma nowych meczów.",
        NextCodeStatus.NewCode => $"Połączenie działa. Znaleziono nowszy mecz - {newMatchHint}.",
        _ => result.Message ?? result.Status.ToString()
    };

    private SteamWebApi Api() => new(_http, _apiBaseUrl);

    private T OnUi<T>(Func<T> action)
    {
        if (_disposed || _ui.IsDisposed)
        {
            throw new ObjectDisposedException(nameof(IngestCoordinator));
        }

        return _ui.InvokeRequired ? (T)_ui.Invoke(action)! : action();
    }

    public Task<BridgeStatus> GetStatusAsync(CancellationToken ct) => Task.FromResult(OnUi(BuildStatus));

    /// <summary>Wizard settings shared with the Web page (see <see cref="SetupSettingsService"/>).</summary>
    public SetupSettingsService Setup { get; }

    public Task<SetupState?> GetSetupAsync(CancellationToken ct) => Task.FromResult<SetupState?>(OnUi(Setup.GetState));

    public Task<SetupSaveResult> SaveSetupAsync(SetupSaveRequest request, CancellationToken ct) =>
        Task.FromResult(OnUi(() => Setup.Save(request)));

    private SetupSteamLink SteamLinkFor(ulong? steamId)
    {
        var hasShare = false;
        if (steamId is { } sid)
        {
            try
            {
                EnsureDb(_settingsStore.Load().EffectiveIngest);
                hasShare = _store!.GetChain(sid.ToString(CultureInfo.InvariantCulture)) is not null;
            }
            catch (Exception ex)
            {
                Log("Kreator: " + ex.Message);
            }
        }

        return new SetupSteamLink(_secrets.Get(SecretKeys.AuthCode) is not null, hasShare);
    }

    public Task<string?> GetApiKeyAsync(CancellationToken ct) => Task.FromResult(_secrets.Get(SecretKeys.SteamApiKey));

    public Task<BridgeUploadResult> UploadAsync(BridgeUploadRequest request, CancellationToken ct) =>
        Task.FromResult(OnUi(() => AcceptManualUpload(request)));

    private BridgeUploadResult AcceptManualUpload(BridgeUploadRequest request)
    {
        try
        {
            EnsureDb(_settingsStore.Load().EffectiveIngest);
            var queue = _queue!;
            var root = ManualUploads.Root();
            var dir = Path.Combine(root, request.Directory);
            if (!ManualUploads.IsValidUploadId(request.Directory) || !Directory.Exists(dir) || !ManualUploads.IsInside(root, dir))
            {
                return new BridgeUploadResult(false, null, "Niepoprawny lub brakujący katalog wgrywania.");
            }

            var demoPath = Path.Combine(dir, request.DemoFile);
            if (!ManualUploads.IsInside(dir, demoPath) || !File.Exists(demoPath))
            {
                return new BridgeUploadResult(false, null, "Brak pliku demo w katalogu wgrywania.");
            }

            using (var head = File.OpenRead(demoPath))
            {
                var buf = new byte[8];
                if (head.Read(buf, 0, buf.Length) < buf.Length)
                {
                    return new BridgeUploadResult(false, null, "Plik demo jest za krótki lub uszkodzony.");
                }

                if (!ManualUploads.HasExpectedSignature(UploadKind.Demo, request.DemoFile, buf))
                {
                    return new BridgeUploadResult(false, null, "Plik nie wygląda na demo CS2 (.dem), archiwum .bz2 albo .zip.");
                }
            }

            string? mousePath = null;
            if (!string.IsNullOrWhiteSpace(request.MouseFile))
            {
                mousePath = Path.Combine(dir, request.MouseFile);
                if (!ManualUploads.IsInside(dir, mousePath) || !File.Exists(mousePath) || !ManualUploads.IsMouseLogName(request.MouseFile))
                {
                    return new BridgeUploadResult(false, null, "Niepoprawny plik logu myszy (.mll.gz).");
                }
            }

            string? keyboardPath = null;
            if (!string.IsNullOrWhiteSpace(request.KeyboardFile))
            {
                keyboardPath = Path.Combine(dir, request.KeyboardFile);
                if (!ManualUploads.IsInside(dir, keyboardPath) || !File.Exists(keyboardPath) || !ManualUploads.IsKeyboardLogName(request.KeyboardFile))
                {
                    return new BridgeUploadResult(false, null, "Niepoprawny plik logu klawiatury (.csv.gz).");
                }
            }

            DateTimeOffset? logStartUtc = null;
            DateTimeOffset? logEndUtc = null;
            if (mousePath is not null)
            {
                try
                {
                    var bounds = Cs2FusionService.ReadMouseSessionBounds(mousePath);
                    if (bounds.EpochStartMs is { } s)
                    {
                        logStartUtc = DateTimeOffset.FromUnixTimeMilliseconds(s);
                    }

                    if (bounds.EpochEndMs is { } e)
                    {
                        logEndUtc = DateTimeOffset.FromUnixTimeMilliseconds(e);
                    }
                }
                catch
                {
                    // Header unreadable — pairing will retry later during ingest.
                }
            }

            var payload = new ManualJobPayload
            {
                UploadDirectory = request.Directory,
                OriginalName = request.OriginalName,
                MouseLogPath = mousePath,
                KeyboardLogPath = keyboardPath,
                FileTimeUtc = request.FileTimeUtc,
                LogStartUtc = logStartUtc,
                LogEndUtc = logEndUtc,
                UploaderSteamId = request.UploaderSteamId,
                ForcePlayerChoice = request.ForcePlayerChoice
            };
            var job = queue.EnqueueManual(demoPath, payload);
            Log($"Wgrano demo ręcznie (zadanie #{job.Id}).");
            _ = TickAsync();
            return new BridgeUploadResult(true, job.Id, "Mecz jest w kolejce do przetworzenia.");
        }
        catch (Exception ex)
        {
            Log("Wgrywanie meczu: " + ex.Message);
            return new BridgeUploadResult(false, null, "Nie udało się przyjąć pliku (szczegóły w logu aplikacji).");
        }
    }

    public Task<BridgeJobResult> JobActionAsync(BridgeJobRequest request, CancellationToken ct) =>
        Task.FromResult(OnUi(() => RunJobAction(request)));

    private BridgeJobResult RunJobAction(BridgeJobRequest request)
    {
        try
        {
            EnsureDb(_settingsStore.Load().EffectiveIngest);
            var queue = _queue!;
            BridgeJobResult result;
            switch (request.Action)
            {
                case "approveAll":
                {
                    var count = queue.ApproveAllDiscovered();
                    result = new BridgeJobResult(true, count, count == 0 ? "Nic nie czeka na zatwierdzenie." : $"Zatwierdzono: {count}.");
                    break;
                }

                case "approve":
                    result = WithJob(queue, request.JobId, job => job.State == JobStates.Discovered,
                        "Ten mecz nie czeka już na zatwierdzenie.", id => queue.Approve(id), "Zatwierdzono.");
                    break;

                case "reject":
                    result = WithJob(queue, request.JobId, _ => true, "", id => queue.TryReject(id), "Odrzucono.",
                        "Mecz jest teraz przetwarzany - nie można go odrzucić.");
                    break;

                case "retry":
                    result = WithJob(queue, request.JobId, job => job.State == JobStates.Failed,
                        "Ponowić można tylko zadanie zakończone błędem.", id => queue.Retry(id), "Ponawiam.");
                    break;

                case "selectPlayer":
                {
                    if (string.IsNullOrWhiteSpace(request.SteamId))
                    {
                        return new BridgeJobResult(false, 0, "Brak SteamID64 gracza.");
                    }

                    var sid = request.SteamId;
                    result = WithJob(queue, request.JobId,
                        job => job.State == JobStates.AwaitingPlayer && job.IsManual,
                        "Najpierw wybierz gracza na liście (lub poczekaj na listę z dema).",
                        id => queue.SelectPlayer(id, sid!), "Wybrano gracza — kontynuuję analizę.",
                        "Ten gracz nie jest na liście dema albo zadanie nie czeka na wybór.");
                    break;
                }

                default:
                    return new BridgeJobResult(false, 0, "Nieznana akcja.");
            }

            if (result.Changed > 0)
            {
                Log($"Kolejka (Web): {request.Action}{(request.JobId is { } id ? " #" + id.ToString(CultureInfo.InvariantCulture) : "")} - {result.Message}");
                if (request.Action != "reject")
                {
                    _ = TickAsync();
                }
            }

            return result;
        }
        catch (Exception ex)
        {
            Log("Akcja kolejki: " + ex.Message);
            return new BridgeJobResult(false, 0, "Nie udało się wykonać akcji (szczegóły w logu aplikacji).");
        }
    }

    private static BridgeJobResult WithJob(
        JobQueue queue, long? jobId, Func<IngestJob, bool> allowed, string notAllowed, Action<long> act, string done) =>
        WithJob(queue, jobId, allowed, notAllowed, id => { act(id); return true; }, done, notAllowed);

    private static BridgeJobResult WithJob(
        JobQueue queue, long? jobId, Func<IngestJob, bool> allowed, string notAllowed, Func<long, bool> act, string done, string refused)
    {
        if (jobId is not { } id || queue.Get(id) is not { } job)
        {
            return new BridgeJobResult(false, 0, "Nie ma takiego zadania.");
        }

        if (!allowed(job))
        {
            return new BridgeJobResult(false, 0, notAllowed);
        }

        return act(id) ? new BridgeJobResult(true, 1, done) : new BridgeJobResult(false, 0, refused);
    }

    public int PendingApprovalCount()
    {
        try
        {
            EnsureDb(_settingsStore.Load().EffectiveIngest);
            return _queue!.InState(JobStates.Discovered).Count;
        }
        catch
        {
            return 0;
        }
    }

    public string ApprovePending()
    {
        try
        {
            EnsureDb(_settingsStore.Load().EffectiveIngest);
            var count = _queue!.ApproveAllDiscovered();
            if (count == 0)
            {
                return "Nic nie czeka na zatwierdzenie.";
            }

            Log($"Zatwierdzono {count} meczów z okna importu.");
            _ = TickAsync();
            return $"Zatwierdzono: {count}. Po zamknięciu CS2 pobiorę demo z CDN (GC na Twoim koncie), potem analiza — postęp na stronie Mecze.";
        }
        catch (Exception ex)
        {
            return "Nie udało się: " + ex.Message;
        }
    }

    private BridgeStatus BuildStatus()
    {
        var app = _settingsStore.Load();
        var ingest = app.EffectiveIngest;
        string? chain = null;
        var matches = 0;
        var active = 0;
        var processing = false;
        try
        {
            EnsureDb(ingest);
            chain = app.LocalPlayerSteamId is { } sid ? _store!.GetChain(sid.ToString(CultureInfo.InvariantCulture)) : null;
            matches = _store!.ListMatches().Count;
            var jobs = _queue!.List(includeTerminal: false);
            active = jobs.Count;
            processing = jobs.Any(j => j.State == JobStates.Processing);
        }
        catch (Exception ex)
        {
            Log("Status: " + ex.Message);
        }

        var hasKey = _secrets.Get(SecretKeys.SteamApiKey) is not null;
        var hasAuth = _secrets.Get(SecretKeys.AuthCode) is not null;
        var ready = hasKey && hasAuth && app.LocalPlayerSteamId is not null && chain is not null;
        var cs2Now = IsCs2Running();
        var hasGc = Cs2GcDemoResolver.HasStoredSession(_secrets);
        var waitingDemo = false;
        try
        {
            waitingDemo = _queue is not null &&
                _queue.InState(JobStates.DemoPending).Any(j => j.Approved && j.ShareCode is not null && j.DemoUrl is null);
        }
        catch
        {
            // status must stay best-effort
        }

        var state = ingest.Mode == IngestMode.Off ? "Import wyłączony w ustawieniach tray."
            : !ready ? "Brakuje danych połączenia (klucz, kod uwierzytelniający, SteamID lub ostatni share code)."
            : !hasGc && waitingDemo ? "Brak sesji GC — jednorazowo Start-AimDNA.bat -GcLogin (konto CS2, gra zamknięta)."
            : hasGc && cs2Now && waitingDemo ? "CS2 działa — demo pobiorę automatycznie zaraz po zamknięciu gry."
            : processing ? "Przetwarzanie meczu…"
            : active > 0 ? $"W kolejce: {active}."
            : "Gotowy - czeka na nowe mecze.";

        return new BridgeStatus(
            typeof(IngestCoordinator).Assembly.GetName().Version?.ToString() ?? "?",
            app.LocalPlayerSteamId?.ToString(CultureInfo.InvariantCulture),
            hasAuth,
            hasKey,
            chain,
            ingest.Mode.ToString(),
            ingest.ConfiguredVia,
            ingest.ConfiguredUtc,
            ingest.ConfiguredName,
            cs2Now,
            matches,
            active,
            _lastPollUtc,
            _lastPollMessage,
            state);
    }

    private sealed record WebApplied(BridgeConfigureResult? Failure, string? Key, string SteamText, string? Auth, string? Code);

    public async Task<BridgeConfigureResult> ConfigureAsync(BridgeConfigureRequest request, CancellationToken ct)
    {
        var applied = OnUi(() => ApplyFromWeb(request));
        if (applied.Failure is not null)
        {
            return applied.Failure;
        }

        string checkStatus;
        string message;
        if (applied.Key is null)
        {
            checkStatus = "skipped";
            message = "Dane zapisane, ale brakuje klucza Steam Web API (ani w loggerze, ani w aplikacji Web) - wpisz go w oknie „Import meczów”.";
        }
        else
        {
            var result = await Api().GetNextMatchSharingCodeAsync(
                applied.Key, applied.SteamText, applied.Auth!, applied.Code!, ct);
            checkStatus = result.Status.ToString();
            message = DescribeCheck(result, "trafi do kolejki przy najbliższym sprawdzeniu");
        }

        OnUi(() =>
        {
            _lastPollUtc = DateTimeOffset.UtcNow;
            _lastPollMessage = "sprawdzenie po połączeniu ze stroną: " + message;
            _nextPoll = DateTimeOffset.MinValue;
            _lastWarnedStatus = null;
            Balloon($"{AppBranding.Name} - połączono ze Steam",
                $"Dane przyszły ze strony Web{(string.IsNullOrWhiteSpace(request.Name) ? "" : " (" + request.Name + ")")}. Sprawdzam mecze.",
                ToolTipIcon.Info);
            _ = TickAsync();
            return true;
        });

        return new BridgeConfigureResult(true, checkStatus, message);
    }

    private WebApplied ApplyFromWeb(BridgeConfigureRequest request)
    {
        var app = _settingsStore.Load();
        var ingest = app.EffectiveIngest;
        var steam = ulong.Parse(request.SteamId, CultureInfo.InvariantCulture);
        EnsureDb(ingest);

        var code = request.ShareCode ?? _store!.GetChain(request.SteamId);
        var auth = request.AuthCode ?? _secrets.Get(SecretKeys.AuthCode);
        var errors = new Dictionary<string, string>();
        if (auth is null)
        {
            errors[InputValidation.AuthCodeField] = "Logger nie ma jeszcze Game Authentication Code - wklej go.";
        }

        if (code is null)
        {
            errors[InputValidation.ShareCodeField] = "Logger nie ma ostatniego share code dla tego konta - wklej go.";
        }

        if (errors.Count > 0)
        {
            return new WebApplied(new BridgeConfigureResult(false, "skipped", string.Join(" ", errors.Values), errors), null, request.SteamId, null, null);
        }

        // One application-wide Web API key: the logger keeps its own if it has one, otherwise it adopts the Web app's.
        var key = _secrets.Get(SecretKeys.SteamApiKey);
        if (key is null && request.ApiKey is not null)
        {
            _secrets.Set(SecretKeys.SteamApiKey, request.ApiKey);
            key = request.ApiKey;
        }

        if (request.AuthCode is not null)
        {
            _secrets.Set(SecretKeys.AuthCode, request.AuthCode);
        }

        if (request.ShareCode is not null)
        {
            _store!.SetChain(request.SteamId, request.ShareCode);
        }

        ingest.ConfiguredVia = "web";
        ingest.ConfiguredUtc = DateTimeOffset.UtcNow;
        ingest.ConfiguredName = request.Name;
        app.Ingest = ingest;
        app.LocalPlayerSteamId = steam;
        _settingsStore.Save(app);
        _steamIdChanged(steam);
        Log($"Dane połączenia ze Steam ustawione ze strony Web (konto {request.Name ?? request.SteamId}).");
        return new WebApplied(null, key, request.SteamId, auth, code);
    }

    public string DownloadInCs2()
    {
        try
        {
            var app = _settingsStore.Load();
            EnsureDb(app.EffectiveIngest);
            var job = _queue!.List(includeTerminal: false)
                .Where(j => j.ShareCode is not null && j.DemoPath is null)
                .OrderByDescending(j => j.Id)
                .FirstOrDefault();
            string? code = job?.ShareCode;
            var fromChain = false;
            if (code is null && app.LocalPlayerSteamId is { } steam)
            {
                code = _store!.GetChain(steam.ToString(CultureInfo.InvariantCulture));
                fromChain = code is not null;
            }

            if (code is null)
            {
                return "Brak share code do pobrania - uzupełnij ostatni share code.";
            }

            if (job is not null)
            {
                _queue.Approve(job.Id);
                _queue.RegisterTrigger(job.Id);
            }

            Clipboard.SetText(ShareCode.ConsoleCommand(code));
            var running = IsCs2Running();
            LaunchSteamUrl(code);
            return (running
                       ? "Przekazano polecenie do CS2 przez Steam."
                       : "CS2 nie działa - Steam uruchomi grę z poleceniem pobrania.") +
                   $" Na wszelki wypadek skopiowano do schowka: {ShareCode.ConsoleCommand(code)}" +
                   (fromChain ? " (ostatni znany mecz)." : ".");
        }
        catch (Exception ex)
        {
            return "Nie udało się: " + ex.Message;
        }
    }

    public void OpenDashboard()
    {
        var ingest = _settingsStore.Load().EffectiveIngest;
        OpenUrl(ingest.DashboardUrl.TrimEnd('/') + "/matches", ingest);
    }

    public string QueueSummary()
    {
        try
        {
            var ingest = _settingsStore.Load().EffectiveIngest;
            EnsureDb(ingest);
            var active = _queue!.List(includeTerminal: false);
            var matches = _store!.ListMatches().Count;
            var poll = _lastPollUtc is { } t ? $"{t.ToLocalTime():HH:mm}: {_lastPollMessage}" : _lastPollMessage;
            return $"Mecze w bazie: {matches}; w kolejce: {active.Count}. Ostatnie sprawdzenie Steam - {poll}.";
        }
        catch (Exception ex)
        {
            return "Baza niedostępna: " + ex.Message;
        }
    }

    /// <summary>Tests redirect the log so they never touch the real one.</summary>
    internal static string? LogDirectoryOverride { get; set; }

    private static void Log(string line)
    {
        try
        {
            var dir = LogDirectoryOverride ?? IngestSettings.DefaultWorkRoot();
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "ingest.log");
            if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024)
            {
                File.Move(path, path + ".old", overwrite: true);
            }

            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}");
        }
        catch
        {
            // Logging must never break the tray.
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _bridge?.Dispose();
        _timer.Stop();
        _timer.Dispose();
        _icon.BalloonTipClicked -= OnBalloonClicked;
        try
        {
            if (_worker is { HasExited: false })
            {
                _worker.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Worker already gone.
        }

        _http.Dispose();
        _downloadHttp.Dispose();
        _gate.Dispose();
    }
}
