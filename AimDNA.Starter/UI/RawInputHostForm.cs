using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Globalization;

namespace AimDNA.Starter;

public sealed class RawInputHostForm : Form
{
    private MouseLogWriter _writer;
    private KeyboardLogWriter _keyboardWriter;
    private readonly HashSet<ushort> _movementKeys;
    private readonly Cs2GoDemoParserService _goDemoParser = new();
    private readonly Cs2FusionService _fusionService = new();
    private readonly BehavioralProfilingService _behavioralProfilingService = new();
    private readonly ReactionTimePipeline _reactionTimePipeline = new();
    private readonly Cs2GameStateListener _gsi = new();
    private IngestCoordinator? _ingest;
    private readonly AppSettingsStore _settingsStore;
    private readonly NotifyIcon _notifyIcon;
    private readonly TrayPopupForm _trayPopup;
    private readonly GlobalHotkeyService _hotkeyService = new();
    private readonly System.Windows.Forms.Timer _stateTimer;
    private readonly RawMouseCaptureThread _mouseCapture;
    private readonly nint _rawKeyboardBuffer = Marshal.AllocHGlobal(RawKeyboardBufferBytes);
    private const int RawKeyboardBufferBytes = 256;
    private const bool AutoModeOn = true;
    private const bool RequireForegroundOn = true;
    /// <summary>Manual Stop pauses auto until GSI drops (avoids instant restart while still in-match).</summary>
    private bool _autoPaused;
    private string _logsDirectory;
    private ulong? _localPlayerSteamId;
    private readonly int _mousePollingHz;
    private int? _mouseDpi;
    private readonly SetupSettingsService _setup;
    private SetupWizardForm? _setupWizard;
    private readonly string _mouseCaptureMode;
    private const int MouseMetadataHeaderDelayMs = 3000;
    private DateTimeOffset _lastCanRecordUtc = DateTimeOffset.MinValue;
    private DateTime _ignoreTrayOpenUntilUtc = DateTime.MinValue;
    private long _lastSamplesAccepted;
    private long _lastRateQpc;

    public RawInputHostForm()
    {
        _settingsStore = new AppSettingsStore();
        var settings = _settingsStore.Load();
        _logsDirectory = settings.LogsDirectory;
        _localPlayerSteamId = settings.LocalPlayerSteamId;
        _mousePollingHz = settings.MousePollingHz;
        _mouseDpi = settings.MouseDpi;
        _mouseCaptureMode = MouseCaptureModes.Normalize(settings.MouseCaptureMode);
        _setup = new SetupSettingsService(_settingsStore);
        // Saves from the tray wizard and from the Web page (bridge) both land here.
        _setup.Changed += state => _mouseDpi = state.Profile.MouseDpi;
        Directory.CreateDirectory(_logsDirectory);

        _movementKeys = ConfigScanner.BuildMovementWhitelistOrDefaults();
        _writer = new MouseLogWriter(_logsDirectory);
        _mouseCapture = new RawMouseCaptureThread(
            _mousePollingHz,
            tryUnthrottled: _mouseCaptureMode == MouseCaptureModes.RawInputUnthrottled)
        {
            Sink = _writer,
            RequireForeground = RequireForegroundOn
        };
        _mouseCapture.Start();
        _keyboardWriter = new KeyboardLogWriter(_logsDirectory);

        Text = $"{AppBranding.Name} Raw Input Host";
        ShowInTaskbar = false;
        WindowState = FormWindowState.Minimized;
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        Opacity = 0;
        Load += (_, _) => Hide();

        _trayPopup = new TrayPopupForm();
        WireTrayPopupEvents();

        // Visible must be set after the message loop is running (Shown), otherwise
        // Win11 often never paints the tray icon — especially with a hidden host form.
        _notifyIcon = new NotifyIcon
        {
            Visible = false,
            Text = $"{AppBranding.Name} Logger",
            Icon = AppTrayIcon.Create(32),
            ContextMenuStrip = BuildTrayContextMenu()
        };

        // MouseUp: Deactivate on the open popup runs on MouseDown against the tray,
        // so by MouseUp the popup is already hidden — we must not reopen it.
        _notifyIcon.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                ToggleTrayPopup();
            }
        };

        Shown += (_, _) =>
        {
            Hide();
            _notifyIcon.Visible = true;
            if (!settings.SetupCompleted)
            {
                BeginInvoke(OpenSetupWizard);
            }

            var captureWarning = _mouseCapture.StartError is not null ||
                                 (_mouseCapture.UnthrottledRequested && !_mouseCapture.Unthrottled);
            _notifyIcon.ShowBalloonTip(
                6000,
                AppBranding.Name,
                _mouseCapture.StartError is not null
                    ? $"Przechwytywanie myszy (Raw Input) nie wystartowało: {_mouseCapture.StartError}"
                    : captureWarning
                        ? $"Mysz: Raw Input bez obejścia limitu tła (~125 Hz). {_mouseCapture.UnthrottledFallbackReason}"
                        : $"Działa w tle ({CaptureLabel()}). Ikona: tray przy zegarze (albo „Ukryte ikony” ^). PPM = menu.",
                captureWarning ? ToolTipIcon.Warning : ToolTipIcon.Info);
        };

        _hotkeyService.HotkeyPressed += () => BeginInvoke(ToggleTrayPopup);

        _stateTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        _stateTimer.Tick += (_, _) => UpdateCaptureState();
        _stateTimer.Start();

        _gsi.Start();
        if (!string.IsNullOrEmpty(_gsi.LastError))
        {
            _notifyIcon.ShowBalloonTip(
                6000,
                $"{AppBranding.Name} GSI",
                $"HTTP listener failed (port {_gsi.Port}): {_gsi.LastError}. Try another port or run urlacl.",
                ToolTipIcon.Warning);
        }

        if (!AppCapabilities.LoggerOnly)
        {
            _ingest = new IngestCoordinator(
                _settingsStore,
                _notifyIcon,
                this,
                () => _gsi.CanRecordSession,
                steamId => _localPlayerSteamId = steamId,
                setup: _setup);
            _gsi.MatchEnded += () => _ingest.OnMatchEnded();
            _ingest.Start();
        }
    }

    private void OpenSetupWizard()
    {
        _trayPopup.Hide();
        if (_setupWizard is { IsDisposed: false })
        {
            _setupWizard.Activate();
            return;
        }

        _setupWizard = new SetupWizardForm(
            _setup,
            dashboardUrl: AppCapabilities.LoggerOnly ? null : _settingsStore.Load().EffectiveIngest.DashboardUrl,
            openIngestSettings: AppCapabilities.LoggerOnly ? null : () => _ingest?.ShowSettings(_setupWizard));
        _setupWizard.FormClosed += (_, _) => _setupWizard = null;
        _setupWizard.Show();
        _setupWizard.Activate();
    }

    private void OpenIngestSettings()
    {
        _trayPopup.Hide();
        _ingest?.ShowSettings(null);
    }

    private void WireTrayPopupEvents()
    {
        _trayPopup.AutoMode = AutoModeOn;
        _trayPopup.RequireForeground = RequireForegroundOn;
        _mouseCapture.RequireForeground = RequireForegroundOn;

        _trayPopup.SessionToggleRequested += (_, _) => HandleSessionToggle();
        _trayPopup.ParseDemoGoRequested += async (_, _) => await ParseDemoFileGoAsync();
        _trayPopup.FuseDataRequested += async (_, _) => await FuseDataAsync();
        _trayPopup.BehavioralProfileRequested += async (_, _) => await GenerateBehavioralProfileAsync();
        _trayPopup.ReactionTimePipelineRequested += async (_, _) => await RunReactionTimePipelineAsync();
        _trayPopup.ChooseLogsDirectoryRequested += (_, _) => ChooseLogsDirectory();
        _trayPopup.ConfigureSteamIdRequested += (_, _) => ConfigureLocalPlayerSteamId();
        _trayPopup.IngestSettingsRequested += (_, _) => BeginInvoke(OpenIngestSettings);
        _trayPopup.SetupWizardRequested += (_, _) => BeginInvoke(OpenSetupWizard);
        _trayPopup.OpenDashboardRequested += (_, _) => BeginInvoke(() => _ingest?.OpenDashboard());
        _trayPopup.OpenLogsFolderRequested += (_, _) => OpenLogsFolder();
        _trayPopup.OpenGsiConfigRequested += (_, _) => OpenGsiConfigFolder();
        _trayPopup.ExitRequested += (_, _) => Close();
        _trayPopup.HiddenByDeactivate += (_, _) =>
        {
            // Same physical click that deactivated the popup will still raise NotifyIcon.MouseUp.
            _ignoreTrayOpenUntilUtc = DateTime.UtcNow.AddMilliseconds(400);
        };
    }

    private void HandleSessionToggle()
    {
        if (_writer.IsSessionActive)
        {
            _autoPaused = true;
            StopSessionInternal();
            UpdateCaptureState();
            return;
        }

        if (!_gsi.CanRecordSession)
        {
            _notifyIcon.ShowBalloonTip(
                7000,
                AppBranding.Name,
                "Brak potwierdzenia GSI (mapa/faza). Skopiuj gamestate_integration_*.cfg do CS2 (game/csgo/cfg) i sprawdź status.",
                ToolTipIcon.Warning);
            return;
        }

        _autoPaused = false;
        StartSessionInternal();
        UpdateCaptureState();
    }

    private void ToggleTrayPopup()
    {
        if (_trayPopup.Visible)
        {
            _trayPopup.Hide();
            return;
        }

        if (DateTime.UtcNow < _ignoreTrayOpenUntilUtc)
        {
            return;
        }

        _trayPopup.AutoMode = AutoModeOn;
        _trayPopup.RequireForeground = RequireForegroundOn;
        UpdateCaptureState();
        _trayPopup.Relayout();
        PositionPopupNearTray();
        // Do not Show(owner): host has Opacity=0 and can make the popup invisible on some builds.
        _trayPopup.Show();
        _trayPopup.BringToFront();
        _trayPopup.Activate();
    }

    private ContextMenuStrip BuildTrayContextMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Otwórz panel", null, (_, _) =>
        {
            BeginInvoke(() =>
            {
                _ignoreTrayOpenUntilUtc = DateTime.MinValue;
                if (!_trayPopup.Visible)
                {
                    ToggleTrayPopup();
                }
                else
                {
                    _trayPopup.BringToFront();
                    _trayPopup.Activate();
                }
            });
        });
        menu.Items.Add("Folder logów", null, (_, _) => BeginInvoke(OpenLogsFolder));
        if (!AppCapabilities.LoggerOnly)
        {
            menu.Items.Add("Uruchom dashboard / Web", null, (_, _) => BeginInvoke(() =>
            {
                _ingest?.OpenDashboard();
            }));
            var approve = new ToolStripMenuItem("Zatwierdź oczekujące mecze", null, (_, _) =>
            {
                _ingest?.ApprovePending();
            }) { Visible = false };
            menu.Items.Add(approve);
            menu.Opening += (_, _) =>
            {
                var pending = _ingest?.PendingApprovalCount() ?? 0;
                approve.Visible = pending > 0;
                approve.Text = $"Zatwierdź oczekujące mecze ({pending})";
            };
            menu.Items.Add("Ustawienia importu meczów…", null, (_, _) => BeginInvoke(OpenIngestSettings));
            menu.Items.Add(BuildWeeklyReportMenu());
        }

        menu.Items.Add("Kreator ustawień…", null, (_, _) => BeginInvoke(OpenSetupWizard));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Wyjdź", null, (_, _) => BeginInvoke(Close));
        return menu;
    }

    /// <summary>Podmenu „Raport tygodniowy”: podsumowanie tygodnia liczone przy otwarciu, link do /raport i przełącznik powiadomień.</summary>
    private ToolStripMenuItem BuildWeeklyReportMenu()
    {
        var root = new ToolStripMenuItem("Raport tygodniowy");
        root.DropDownItems.Add(new ToolStripMenuItem("…") { Enabled = false });
        root.DropDownOpening += (_, _) =>
        {
            root.DropDownItems.Clear();
            var report = _ingest?.BuildWeeklyReport();
            if (report is null)
            {
                root.DropDownItems.Add(new ToolStripMenuItem("Brak danych o meczach") { Enabled = false });
            }
            else
            {
                root.DropDownItems.Add(new ToolStripMenuItem($"Tydzień {report.IsoWeek}: {report.Matches.Count} {AimDNA.Ingest.WeeklyReports.MatchesWord(report.Matches.Count)} ({report.Wins}W/{report.Losses}P)") { Enabled = false });
                var overall = report.Trends.FirstOrDefault(t => t.Definition.Id == AimDNA.Ingest.WeeklyReports.Overall);
                if (overall?.ThisWeek is { } o)
                {
                    var line = overall.Reference is { } p ? $"Overall {p:0} → {o:0} {AimDNA.Ingest.WeeklyReports.Arrow(overall.Direction)}" : $"Overall {o:0}";
                    root.DropDownItems.Add(new ToolStripMenuItem(line) { Enabled = false });
                }

                foreach (var h in report.Headlines.Take(3))
                {
                    root.DropDownItems.Add(new ToolStripMenuItem(h) { Enabled = false });
                }

                if (report.Best is { } best)
                {
                    root.DropDownItems.Add(new ToolStripMenuItem($"Najlepszy mecz: {best.Match.MapName} {best.Match.ScoreText}") { Enabled = false });
                }
            }

            root.DropDownItems.Add(new ToolStripSeparator());
            root.DropDownItems.Add("Pokaż podsumowanie", null, (_, _) => BeginInvoke(() => _ingest?.ShowWeeklyReportBalloon()));
            root.DropDownItems.Add("Otwórz pełny raport w panelu", null, (_, _) => BeginInvoke(() => _ingest?.OpenWeeklyReport(report?.WeekStart)));
            var notify = new ToolStripMenuItem("Powiadamiaj w poniedziałek") { CheckOnClick = true, Checked = _ingest?.WeeklyNotificationsEnabled ?? false };
            notify.CheckedChanged += (_, _) =>
            {
                if (_ingest is not null)
                {
                    _ingest.WeeklyNotificationsEnabled = notify.Checked;
                }
            };
            root.DropDownItems.Add(notify);
        };
        return root;
    }

    private void PositionPopupNearTray()
    {
        var cursor = Cursor.Position;
        var screen = Screen.FromPoint(cursor).WorkingArea;
        var width = Math.Max(_trayPopup.Width, _trayPopup.MinimumSize.Width);
        var height = Math.Max(_trayPopup.Height, 120);
        var x = Math.Clamp(cursor.X - width / 2, screen.Left, screen.Right - width);
        var y = Math.Clamp(cursor.Y - height - 8, screen.Top, screen.Bottom - height);
        // If cursor is in the tray (near bottom), keep popup above the taskbar edge.
        if (y + height > screen.Bottom - 4)
        {
            y = screen.Bottom - height - 8;
        }

        _trayPopup.Location = new Point(x, y);
    }

    private void OpenLogsFolder()
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = _logsDirectory,
            UseShellExecute = true
        });
    }

    private void OpenGsiConfigFolder()
    {
        var dir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        Process.Start(new ProcessStartInfo
        {
            FileName = dir,
            UseShellExecute = true
        });
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        RegisterKeyboardRawInput();
        if (!_hotkeyService.TryRegister(Handle))
        {
            _notifyIcon.ShowBalloonTip(
                6000,
                AppBranding.Name,
                $"Nie udało się zarejestrować skrótu {TrayUiSettings.HotkeyModifiers}+{TrayUiSettings.HotkeyKey}: {_hotkeyService.LastError}",
                ToolTipIcon.Warning);
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (_hotkeyService.ProcessHotkeyMessage(m.Msg, m.WParam))
        {
            return;
        }

        if (m.Msg == RawInputInterop.WM_INPUT && TryReadRawKeyboard(m.LParam, out var keyboard))
        {
            TryHandleRawKeyboard(keyboard);
        }

        base.WndProc(ref m);
    }

    /// <summary>Mouse Raw Input is owned by <see cref="RawMouseCaptureThread"/>; this window takes keyboard only.</summary>
    private void RegisterKeyboardRawInput()
    {
        var devices = new[]
        {
            new RawInputInterop.RAWINPUTDEVICE
            {
                usUsagePage = RawInputInterop.HID_USAGE_PAGE_GENERIC,
                usUsage = RawInputInterop.HID_USAGE_GENERIC_KEYBOARD,
                dwFlags = RawInputInterop.RIDEV_INPUTSINK,
                hwndTarget = Handle
            }
        };

        var ok = RawInputInterop.RegisterRawInputDevices(
            devices,
            (uint)devices.Length,
            (uint)Marshal.SizeOf<RawInputInterop.RAWINPUTDEVICE>());

        if (!ok)
        {
            var error = Marshal.GetLastWin32Error();
            throw new InvalidOperationException($"RegisterRawInputDevices failed. Win32Error={error}");
        }
    }

    private void TryHandleRawKeyboard(RawInputInterop.RAWKEYBOARD keyboard)
    {
        if (!_writer.IsSessionActive || !_gsi.CanRecordSession)
        {
            return;
        }

        if (RequireForegroundOn && !ProcessForegroundHelper.IsForegroundCounterStrike2())
        {
            return;
        }

        var virtualKey = keyboard.VKey;
        if (virtualKey == 0xFF)
        {
            return;
        }

        if (!_movementKeys.Contains(virtualKey))
        {
            return;
        }

        var isKeyUp = (keyboard.Flags & RawInputInterop.RI_KEY_BREAK) != 0;
        var state = (byte)(isKeyUp ? 0 : 1);
        _keyboardWriter.Enqueue(virtualKey, state);
    }

    private bool TryReadRawKeyboard(nint rawInputHandle, out RawInputInterop.RAWKEYBOARD keyboard)
    {
        keyboard = default;
        var headerBytes = Marshal.SizeOf<RawInputInterop.RAWINPUTHEADER>();
        var size = (uint)RawKeyboardBufferBytes;
        var read = RawInputInterop.GetRawInputData(
            rawInputHandle,
            RawInputInterop.RID_INPUT,
            _rawKeyboardBuffer,
            ref size,
            (uint)headerBytes);
        if (read == uint.MaxValue || read == 0 ||
            Marshal.ReadInt32(_rawKeyboardBuffer) != RawInputInterop.RIM_TYPEKEYBOARD)
        {
            return false;
        }

        keyboard = Marshal.PtrToStructure<RawInputInterop.RAWKEYBOARD>(_rawKeyboardBuffer + headerBytes);
        return true;
    }

    private void UpdateCaptureState()
    {
        var nowUtc = DateTimeOffset.UtcNow;
        if (_gsi.CanRecordSession)
        {
            _lastCanRecordUtc = nowUtc;
        }
        else if (_autoPaused)
        {
            // Resume auto after leaving a match / losing GSI.
            _autoPaused = false;
        }

        if (AutoModeOn && !_autoPaused && !_writer.IsSessionActive && _gsi.CanRecordSession)
        {
            StartSessionInternal();
        }
        else if (AutoModeOn && _writer.IsSessionActive && !_gsi.CanRecordSession)
        {
            var grace = TimeSpan.FromSeconds(30);
            if (_lastCanRecordUtc == DateTimeOffset.MinValue || (nowUtc - _lastCanRecordUtc) >= grace)
            {
                StopSessionInternal();
            }
        }

        var state = _writer.IsSessionActive ? "Recording" : "Idle";
        var gsi = _gsi.CanRecordSession
            ? "GSI OK"
            : _gsi.IsReceiving
                ? "GSI: mapa/faza OFF"
                : "GSI: brak danych";
        var statusText = $"{state} · AUTO · {gsi}";
        var nowQpc = Stopwatch.GetTimestamp();
        var accepted = _writer.SamplesAccepted;
        string? rateText = null;
        string? totalText = null;
        string? droppedText = null;
        if (_writer.IsSessionActive)
        {
            totalText = accepted.ToString(CultureInfo.InvariantCulture);
            if (_lastRateQpc > 0 && accepted >= _lastSamplesAccepted)
            {
                var seconds = (nowQpc - _lastRateQpc) / (double)Stopwatch.Frequency;
                var rate = seconds > 0 ? (accepted - _lastSamplesAccepted) / seconds : 0;
                rateText = rate.ToString("F0", CultureInfo.InvariantCulture);
            }

            if (_writer.DroppedSamples > 0)
            {
                droppedText = _writer.DroppedSamples.ToString(CultureInfo.InvariantCulture);
            }
        }

        _lastSamplesAccepted = accepted;
        _lastRateQpc = nowQpc;
        _trayPopup.UpdateSessionStats(rateText, totalText, droppedText);
        _trayPopup.UpdateStatus(statusText, _writer.IsSessionActive);
        _notifyIcon.Text = $"{AppBranding.Name} Logger - {(_writer.IsSessionActive ? "Recording" : "Idle")} ({CaptureLabel()})";
    }

    private string CaptureLabel() => _mouseCapture.Unthrottled ? "RI bez limitu tła" : "RI, limit tła ~125 Hz";

    private void StartSessionInternal()
    {
        _lastCanRecordUtc = DateTimeOffset.UtcNow;
        _mouseCapture.LeftButtonDown = null;
        var rateBaseline = _mouseCapture.ReportIntervalSnapshot();
        _writer.StartSession(
            () => MouseSessionMetadata.Build(_mouseCapture, _mouseDpi, _mouseCaptureMode, rateBaseline),
            MouseMetadataHeaderDelayMs);
        _keyboardWriter.StartSession(_writer.SessionGuid);
    }

    private void ChooseLogsDirectory()
    {
        if (_writer.IsSessionActive)
        {
            _notifyIcon.ShowBalloonTip(
                4000,
                AppBranding.Name,
                "Zatrzymaj aktywną sesję, aby zmienić folder logów.",
                ToolTipIcon.Warning);
            return;
        }

        using var dialog = new FolderBrowserDialog
        {
            Description = "Wybierz folder dla logów (mysz, klawiatura)",
            UseDescriptionForTitle = true,
            InitialDirectory = _logsDirectory,
            ShowNewFolderButton = true
        };

        if (dialog.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            return;
        }

        ApplyLogsDirectory(dialog.SelectedPath);
    }

    private void ApplyLogsDirectory(string newDirectory)
    {
        Directory.CreateDirectory(newDirectory);
        _logsDirectory = newDirectory;
        SaveSettings();

        _mouseCapture.Sink = null;
        _keyboardWriter.Dispose();
        _writer.Dispose();

        _writer = new MouseLogWriter(_logsDirectory);
        _mouseCapture.Sink = _writer;
        _keyboardWriter = new KeyboardLogWriter(_logsDirectory);

        _notifyIcon.ShowBalloonTip(
            4000,
            AppBranding.Name,
            $"Nowy folder logów: {_logsDirectory}",
            ToolTipIcon.Info);
    }

    private async Task ParseDemoFileGoAsync()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Wybierz plik demo CS2",
            Filter = "CS2 demo (*.dem)|*.dem|All files (*.*)|*.*",
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        try
        {
            _notifyIcon.ShowBalloonTip(
                2000,
                $"{AppBranding.Name} Demo",
                "Parsowanie .dem (Go) rozpoczęte...",
                ToolTipIcon.Info);

            var outputJson = await _goDemoParser.ParseToJsonAsync(dialog.FileName, _logsDirectory);
            _notifyIcon.ShowBalloonTip(
                6000,
                $"{AppBranding.Name} Demo",
                $"Zakończono parsowanie .dem. Zapisano: {outputJson}",
                ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            _notifyIcon.ShowBalloonTip(
                8000,
                $"{AppBranding.Name} Demo",
                $"Parsowanie .dem nie powiodło się: {ex.Message}",
                ToolTipIcon.Warning);
        }
    }

    private async Task FuseDataAsync()
    {
        using var parsedDialog = new OpenFileDialog
        {
            Title = "Wybierz JSON z parsera demo",
            Filter = "Parsed demo JSON (*.json)|*.json|All files (*.*)|*.*",
            CheckFileExists = true,
            InitialDirectory = _logsDirectory
        };
        if (parsedDialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var suggestedMouse = Directory.Exists(_logsDirectory)
            ? Directory.GetFiles(_logsDirectory, "mouse_log_*.mll.gz")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault()
            : null;

        using var mouseDialog = new OpenFileDialog
        {
            Title = "Wybierz log myszy (.mll.gz)",
            Filter = "Mouse logs (*.mll.gz)|*.mll.gz|All files (*.*)|*.*",
            CheckFileExists = true,
            InitialDirectory = _logsDirectory,
            FileName = suggestedMouse is not null ? Path.GetFileName(suggestedMouse) : string.Empty
        };
        if (mouseDialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var mousePath = mouseDialog.FileName;

        using var keyboardDialog = new OpenFileDialog
        {
            Title = "Opcjonalnie: wybierz log klawiatury (.csv.gz)",
            Filter = "Keyboard logs (*.csv.gz)|*.csv.gz|All files (*.*)|*.*",
            CheckFileExists = true,
            InitialDirectory = _logsDirectory
        };
        var keyboardPath = keyboardDialog.ShowDialog(this) == DialogResult.OK
            ? keyboardDialog.FileName
            : null;

        try
        {
            _notifyIcon.ShowBalloonTip(
                2500,
                $"{AppBranding.Name} Fusion",
                "Synchronizacja logów z demo rozpoczęta...",
                ToolTipIcon.Info);

            var (outputPath, fused) = await _fusionService.FuseToJsonAsync(
                parsedDialog.FileName,
                mousePath,
                keyboardPath,
                _logsDirectory,
                _localPlayerSteamId);

            var verdict = fused.SyncPassed
                ? "Sync PASS"
                : $"Sync FAIL (wykluczone z RT): {fused.SyncReport?.FailureReason}";
            _notifyIcon.ShowBalloonTip(
                9000,
                $"{AppBranding.Name} Fusion",
                $"{verdict}. Zapisano: {outputPath}",
                fused.SyncPassed ? ToolTipIcon.Info : ToolTipIcon.Warning);
        }
        catch (Exception ex)
        {
            _notifyIcon.ShowBalloonTip(
                9000,
                $"{AppBranding.Name} Fusion",
                $"Fuzja nie powiodła się: {ex.Message}",
                ToolTipIcon.Warning);
        }
    }

    private async Task GenerateBehavioralProfileAsync()
    {
        using var parsedDialog = new OpenFileDialog
        {
            Title = "Wybierz JSON z parsera demo (cs2_demo_parsed_*.json)",
            Filter = "Parsed demo JSON (*.json)|*.json|All files (*.*)|*.*",
            CheckFileExists = true,
            InitialDirectory = _logsDirectory
        };
        if (parsedDialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        try
        {
            _notifyIcon.ShowBalloonTip(
                2500,
                $"{AppBranding.Name} Profiling",
                "Generowanie raportu behawioralnego (demo-only)...",
                ToolTipIcon.Info);

            var output = await _behavioralProfilingService.GenerateReportFromParsedAsync(
                parsedDialog.FileName,
                _logsDirectory);

            _notifyIcon.ShowBalloonTip(
                8000,
                $"{AppBranding.Name} Profiling",
                $"Raport gotowy. JSON: {output.ReportJsonPath} | CSV: {output.ReportCsvPath}",
                ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            _notifyIcon.ShowBalloonTip(
                9000,
                $"{AppBranding.Name} Profiling",
                $"Generowanie raportu nie powiodło się: {ex.Message}",
                ToolTipIcon.Warning);
        }
    }

    private async Task RunReactionTimePipelineAsync()
    {
        using var parsedDialog = new OpenFileDialog
        {
            Title = "Wybierz JSON z parsera Go (cs2_demo_parsed_*.json)",
            Filter = "Parsed demo JSON (*.json)|*.json|All files (*.*)|*.*",
            CheckFileExists = true,
            InitialDirectory = _logsDirectory
        };
        if (parsedDialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var suggestedMouse = Directory.Exists(_logsDirectory)
            ? Directory.GetFiles(_logsDirectory, "mouse_log_*.mll.gz")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault()
            : null;

        using var mouseDialog = new OpenFileDialog
        {
            Title = "Wybierz log myszy z tej samej sesji (.mll.gz)",
            Filter = "Mouse logs (*.mll.gz)|*.mll.gz|All files (*.*)|*.*",
            CheckFileExists = true,
            InitialDirectory = _logsDirectory,
            FileName = suggestedMouse is not null ? Path.GetFileName(suggestedMouse) : string.Empty
        };
        if (mouseDialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        string? manifestPath = null;
        using var manifestDialog = new OpenFileDialog
        {
            Title = "Opcjonalnie: pair manifest (*.json)",
            Filter = "Pair manifest (*.json)|*.json|All files (*.*)|*.*",
            CheckFileExists = true,
            InitialDirectory = _logsDirectory
        };
        if (manifestDialog.ShowDialog(this) == DialogResult.OK)
        {
            manifestPath = manifestDialog.FileName;
        }

        try
        {
            _notifyIcon.ShowBalloonTip(
                2500,
                $"{AppBranding.Name} RT",
                "Pipeline RT v1 (HasSpotted) — sync + quality gates...",
                ToolTipIcon.Info);

            PairManifest? manifest = null;
            if (!string.IsNullOrWhiteSpace(manifestPath))
            {
                manifest = await PairManifest.LoadAsync(manifestPath);
            }
            else
            {
                // Minimal in-memory manifest for integrity (session id from mouse log).
                var bounds = Cs2FusionService.ReadMouseSessionBounds(mouseDialog.FileName);
                manifest = new PairManifest
                {
                    SessionId = bounds.SessionGuid,
                    LocalPlayerSteamId = _localPlayerSteamId,
                    ParsedDemoJsonPath = parsedDialog.FileName,
                    MouseLogPath = mouseDialog.FileName
                };
            }

            var output = await _reactionTimePipeline.RunAsync(new ReactionTimePipelineRequest
            {
                ParsedDemoJsonPath = parsedDialog.FileName,
                MouseLogPath = mouseDialog.FileName,
                OutputDirectory = _logsDirectory,
                LocalPlayerSteamId = _localPlayerSteamId,
                Manifest = manifest,
                RequireIntegrityPass = true
            });

            var rt = output.Report.ReactionTime;
            var summary =
                $"Sync={(output.Report.SyncPassed ? "PASS" : "FAIL")} " +
                $"ExcludedFromRt={output.Report.ExcludedFromRt} " +
                $"n={rt?.AcceptedCount ?? 0} ant={rt?.AnticipationCount ?? 0} rej={rt?.RejectCount ?? 0}. " +
                $"Raport: {output.ReactionTimeReportPath}";

            _notifyIcon.ShowBalloonTip(
                9000,
                $"{AppBranding.Name} RT",
                summary,
                output.Report.SyncPassed ? ToolTipIcon.Info : ToolTipIcon.Warning);
        }
        catch (Exception ex)
        {
            _notifyIcon.ShowBalloonTip(
                9000,
                $"{AppBranding.Name} RT",
                $"RT pipeline nie powiódł się: {ex.Message}",
                ToolTipIcon.Warning);
        }
    }

    private void StopSessionInternal()
    {
        _mouseCapture.LeftButtonDown = null;
        _keyboardWriter.StopSession();
        _writer.StopSession();
    }

    private void ConfigureLocalPlayerSteamId()
    {
        using var dialog = new Form
        {
            Text = "Ustaw moje SteamID",
            Width = 460,
            Height = 170,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false,
            MinimizeBox = false
        };

        var label = new Label
        {
            Left = 12,
            Top = 12,
            Width = 420,
            Text = "Podaj SteamID64 (np. 7656...), albo zostaw puste aby wyczyścić:"
        };
        var textBox = new TextBox
        {
            Left = 12,
            Top = 40,
            Width = 420,
            Text = _localPlayerSteamId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty
        };
        var okButton = new Button
        {
            Text = "Zapisz",
            Left = 272,
            Top = 76,
            Width = 75,
            DialogResult = DialogResult.OK
        };
        var cancelButton = new Button
        {
            Text = "Anuluj",
            Left = 357,
            Top = 76,
            Width = 75,
            DialogResult = DialogResult.Cancel
        };

        dialog.Controls.Add(label);
        dialog.Controls.Add(textBox);
        dialog.Controls.Add(okButton);
        dialog.Controls.Add(cancelButton);
        dialog.AcceptButton = okButton;
        dialog.CancelButton = cancelButton;

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var raw = textBox.Text.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            _localPlayerSteamId = null;
            SaveSettings();
            _notifyIcon.ShowBalloonTip(3500, AppBranding.Name, "Wyczyszczono SteamID gracza lokalnego.", ToolTipIcon.Info);
            return;
        }

        if (!ulong.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var steamId) || steamId == 0)
        {
            _notifyIcon.ShowBalloonTip(5000, AppBranding.Name, "Nieprawidłowy SteamID64.", ToolTipIcon.Warning);
            return;
        }

        _localPlayerSteamId = steamId;
        SaveSettings();
        _notifyIcon.ShowBalloonTip(4500, AppBranding.Name, $"Ustawiono SteamID lokalnego gracza: {steamId}", ToolTipIcon.Info);
    }

    private void SaveSettings()
    {
        // Load first: DPI, sensitivity, display and import options are edited by the setup wizard (tray or Web page),
        // so the host only writes the fields it owns instead of overwriting newer values with its startup copy.
        var app = _settingsStore.Load();
        app.LogsDirectory = _logsDirectory;
        app.LocalPlayerSteamId = _localPlayerSteamId;
        app.MouseCaptureMode = _mouseCaptureMode;
        _settingsStore.Save(app);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _stateTimer.Stop();
            _setupWizard?.Dispose();
            _ingest?.Dispose();
            _mouseCapture.Dispose();
            _hotkeyService.Dispose();
            _trayPopup.Dispose();
            _notifyIcon.Visible = false;
            _notifyIcon.ContextMenuStrip?.Dispose();
            _notifyIcon.Dispose();
            _gsi.Dispose();
            _keyboardWriter.Dispose();
            _writer.Dispose();
        }

        Marshal.FreeHGlobal(_rawKeyboardBuffer);
        base.Dispose(disposing);
    }
}
