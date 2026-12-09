using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Globalization;
using AimDNA.Ingest;

namespace AimDNA.Starter;

/// <summary>
/// Step-by-step settings wizard of the tray app ("Podaj swoje DPI" → Dalej → …). Steps, texts and validation come from
/// <see cref="SetupSteps"/> / <see cref="SetupValidator"/> in Ingest.Core, the same ones the Web page (/setup) uses, and
/// every "Dalej" saves through <see cref="SetupSettingsService"/>, so the page shows the change right away.
/// </summary>
internal sealed class SetupWizardForm : Form
{
    private const int FormWidth = 640;
    private const int ContentWidth = FormWidth - 64;

    private readonly SetupSettingsService _service;
    private readonly string? _dashboardUrl;
    private readonly Action? _openIngestSettings;
    private readonly IReadOnlyList<SetupStep> _steps;

    private readonly Label _stepCaption;
    private readonly StepStrip _strip;
    private readonly Label _title;
    private readonly Label _lead;
    private readonly FlowLayoutPanel _body;
    private readonly Label _footerNote;
    private readonly Button _back;
    private readonly Button _skip;
    private readonly Button _next;

    private SetupState _state;
    private SetupProfile _draft;
    private int _index;
    private bool _dirty;
    private bool _rendering;
    private bool _saving;
    private Label? _error;
    private Label? _liveMetrics;
    private Func<SetupProfile?>? _collect;

    public SetupWizardForm(SetupSettingsService service, string? dashboardUrl, Action? openIngestSettings, string? startStep = null)
    {
        _service = service;
        _dashboardUrl = dashboardUrl;
        _openIngestSettings = openIngestSettings;
        _state = service.GetState();
        _draft = WithDetectedDefaults(_state);
        _steps = SetupSteps.For(_state.ImportAvailable);
        _index = Math.Max(0, _steps.ToList().FindIndex(s => s.Id == (startStep ?? FirstOpenStep(_state, _steps))));

        Text = $"{AppBranding.Name} — kreator ustawień";
        Icon = AppTrayIcon.Create(32);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = TrayPopupTheme.Background;
        ForeColor = TrayPopupTheme.Text;
        Font = new Font("Segoe UI", 9.5f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(FormWidth, 600);
        KeyPreview = true;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(32, 24, 32, 20),
            BackColor = TrayPopupTheme.Background
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var header = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Width = ContentWidth,
            Margin = Padding.Empty, BackColor = TrayPopupTheme.Background
        };
        _stepCaption = new Label { AutoSize = true, ForeColor = TrayPopupTheme.Muted, Font = new Font("Segoe UI Semibold", 8.5f), Margin = new Padding(0, 0, 0, 6) };
        _strip = new StepStrip { Width = ContentWidth, Height = 6, Margin = new Padding(0, 0, 0, 18) };
        _title = new Label { AutoSize = true, Font = new Font("Segoe UI Semibold", 17f, FontStyle.Bold), ForeColor = TrayPopupTheme.Text, Margin = new Padding(0, 0, 0, 6) };
        _lead = WrapLabel("", TrayPopupTheme.Muted, 9.5f);
        _lead.Margin = new Padding(0, 0, 0, 14);
        header.Controls.AddRange([_stepCaption, _strip, _title, _lead]);

        _body = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
            Margin = Padding.Empty, BackColor = TrayPopupTheme.Background
        };

        var footer = new TableLayoutPanel { ColumnCount = 4, RowCount = 1, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 0) };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _footerNote = new Label { AutoSize = true, ForeColor = TrayPopupTheme.Muted, Font = TrayPopupTheme.SmallFont, Anchor = AnchorStyles.Left, MaximumSize = new Size(260, 0) };
        _back = Pill("Wstecz", TrayPopupTheme.Ghost, TrayPopupTheme.Text, 96);
        _skip = Pill("Pomiń", TrayPopupTheme.Ghost, TrayPopupTheme.Muted, 96);
        _next = Pill("Dalej", TrayPopupTheme.Accent, TrayPopupTheme.AccentInk, 132, bold: true);
        _back.Click += (_, _) => Go(_index - 1);
        _skip.Click += (_, _) => Go(_index + 1);
        _next.Click += (_, _) => Next();
        footer.Controls.Add(_footerNote, 0, 0);
        footer.Controls.Add(_back, 1, 0);
        footer.Controls.Add(_skip, 2, 0);
        footer.Controls.Add(_next, 3, 0);

        root.Controls.Add(header, 0, 0);
        root.Controls.Add(_body, 0, 1);
        root.Controls.Add(footer, 0, 2);
        Controls.Add(root);
        AcceptButton = _next;

        _service.Changed += OnServiceChanged;
        Activated += (_, _) => RefreshFromStore();
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                Close();
            }
        };

        Render();
    }

    private SetupStep Current => _steps[_index];

    /// <summary>Renders every step to PNG files (documentation / thesis screenshots): <c>AimDNA.Starter.exe render-setup out\</c>.</summary>
    internal static void RenderSamples(string outDir)
    {
        Directory.CreateDirectory(outDir);
        var store = new AppSettingsStore(Path.Combine(Path.GetTempPath(), "aimdna-setup-sample-" + Guid.NewGuid().ToString("N") + ".json"));
        var service = new SetupSettingsService(store, () => new Dictionary<string, string> { ["sensitivity"] = "1.25", ["zoom_sensitivity_ratio"] = "1" })
        {
            SteamLink = _ => new SetupSteamLink(false, false)
        };
        foreach (var step in SetupSteps.For(importAvailable: true))
        {
            using var form = new SetupWizardForm(service, "http://localhost:5013", null, step.Id)
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-5000, -5000)
            };
            if (step.Id == SetupSteps.Dpi)
            {
                form._draft = form._draft with { MouseDpi = 800 };
                form.Render();
            }

            form.Show();
            Application.DoEvents();
            using var bitmap = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
            bitmap.Save(Path.Combine(outDir, $"setup-{_stepNo(step)}-{step.Id}.png"), System.Drawing.Imaging.ImageFormat.Png);
        }

        static string _stepNo(SetupStep s) => (SetupSteps.All.ToList().IndexOf(s) + 1).ToString(CultureInfo.InvariantCulture);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _service.Changed -= OnServiceChanged;
        base.OnFormClosed(e);
    }

    private static string FirstOpenStep(SetupState state, IReadOnlyList<SetupStep> steps)
    {
        if (state.Profile.Completed)
        {
            return SetupSteps.Done;
        }

        return state.Profile.MouseDpi is null ? SetupSteps.Dpi : state.Profile.Sensitivity is null ? SetupSteps.Sensitivity : steps[0].Id;
    }

    /// <summary>Sensitivity comes pre-filled from the CS2 config; the user only confirms it.</summary>
    private static SetupProfile WithDetectedDefaults(SetupState state) => state.Profile with
    {
        Sensitivity = state.Profile.Sensitivity ?? state.Detected.Sensitivity,
        ZoomSensitivityRatio = state.Profile.ZoomSensitivityRatio ?? state.Detected.ZoomSensitivityRatio
    };

    private void OnServiceChanged(SetupState state)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(() => OnServiceChanged(state));
            return;
        }

        _state = state;
        if (_saving)
        {
            return;
        }

        if (!_dirty)
        {
            _draft = WithDetectedDefaults(state);
            Render();
        }

        _footerNote.Text = state.UpdatedVia == "web" ? "Zaktualizowano z panelu WWW." : _footerNote.Text;
    }

    private void RefreshFromStore()
    {
        if (_saving || IsDisposed)
        {
            return;
        }

        var fresh = _service.GetState();
        var changed = fresh != _state;
        _state = fresh;
        if (changed && !_dirty)
        {
            _draft = WithDetectedDefaults(fresh);
            Render();
        }
        else if (Current.Id is SetupSteps.Steam or SetupSteps.Done)
        {
            Render();
        }
    }

    private void Go(int index)
    {
        _index = Math.Clamp(index, 0, _steps.Count - 1);
        _dirty = false;
        Render();
    }

    private void Next()
    {
        var collected = _collect?.Invoke();
        if (collected is null && _collect is not null)
        {
            return;
        }

        var draft = collected ?? _draft;
        var last = Current.Id == SetupSteps.Done;
        if (last)
        {
            draft = draft with { Completed = true };
        }

        var errors = SetupValidator.Validate(draft, Current.Id);
        if (errors.Count > 0)
        {
            ShowError(string.Join(" ", errors.Values));
            return;
        }

        _saving = true;
        SetupSaveResult result;
        try
        {
            result = _service.Save(new SetupSaveRequest(draft, Current.Id, "tray"));
        }
        catch (Exception ex)
        {
            ShowError("Nie udało się zapisać ustawień: " + ex.Message);
            return;
        }
        finally
        {
            _saving = false;
        }

        if (!result.Saved)
        {
            ShowError(result.Message);
            return;
        }

        _state = result.State ?? _state;
        _draft = draft;
        _footerNote.Text = "Zapisano · widoczne też w panelu WWW.";
        if (last)
        {
            Close();
            return;
        }

        Go(_index + 1);
    }

    private void ShowError(string text)
    {
        if (_error is null)
        {
            return;
        }

        _error.Text = text;
        _error.Visible = true;
    }

    private void Render()
    {
        _rendering = true;
        SuspendLayout();
        try
        {
            var step = Current;
            _stepCaption.Text = $"KROK {_index + 1} Z {_steps.Count} · {step.Label.ToUpperInvariant()}";
            _strip.Count = _steps.Count;
            _strip.Current = _index;
            _strip.Invalidate();
            _title.Text = step.Question;
            _lead.Text = step.Lead;

            foreach (Control c in _body.Controls.Cast<Control>().ToList())
            {
                c.Dispose();
            }

            _body.Controls.Clear();
            _collect = null;
            _liveMetrics = null;

            switch (step.Id)
            {
                case SetupSteps.Dpi: BuildDpi(); break;
                case SetupSteps.Sensitivity: BuildSensitivity(); break;
                case SetupSteps.Polling: BuildPolling(); break;
                case SetupSteps.Display: BuildDisplay(); break;
                case SetupSteps.Steam: BuildSteam(); break;
                case SetupSteps.Import: BuildImport(); break;
                default: BuildSummary(); break;
            }

            _error = WrapLabel("", TrayPopupTheme.Danger, 9f);
            _error.Visible = false;
            _error.Margin = new Padding(0, 4, 0, 8);
            _body.Controls.Add(_error);

            if (step.Help.Count > 0)
            {
                _body.Controls.Add(HelpCard(step));
            }

            _back.Visible = _index > 0;
            _skip.Visible = step.Optional;
            _next.Text = step.Id == SetupSteps.Done ? "Zakończ" : "Dalej";
        }
        finally
        {
            ResumeLayout(true);
            _rendering = false;
        }
    }

    // ---- steps ----------------------------------------------------------------------------------------------------

    private void BuildDpi()
    {
        var input = BigTextBox(_draft.MouseDpi?.ToString(CultureInfo.InvariantCulture) ?? "", "np. 800");
        var row = Row();
        row.Controls.Add(input);
        row.Controls.Add(new Label { Text = "DPI", AutoSize = true, ForeColor = TrayPopupTheme.Muted, Font = new Font("Segoe UI Semibold", 12f), Margin = new Padding(8, 10, 18, 0) });
        foreach (var preset in new[] { 400, 800, 1200, 1600, 3200 })
        {
            var chip = Pill(preset.ToString(CultureInfo.InvariantCulture), TrayPopupTheme.Ghost, TrayPopupTheme.Text, 58, height: 32);
            chip.Margin = new Padding(0, 6, 6, 0);
            chip.Click += (_, _) => input.Text = preset.ToString(CultureInfo.InvariantCulture);
            row.Controls.Add(chip);
        }

        _body.Controls.Add(row);
        _liveMetrics = WrapLabel("", TrayPopupTheme.Muted, 9f);
        _body.Controls.Add(_liveMetrics);

        int? Parse() => int.TryParse(input.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
        void Live() => _liveMetrics!.Text = _draft.Sensitivity is null
            ? "Czułość z CS2 potwierdzisz w następnym kroku."
            : $"Z czułością {_draft.Sensitivity.Value.ToString("0.###", CultureInfo.InvariantCulture)}: {SetupMath.Describe(Parse(), _draft.Sensitivity)}";
        input.TextChanged += (_, _) => { MarkDirty(); Live(); };
        Live();
        _collect = () =>
        {
            var dpi = Parse();
            if (dpi is null)
            {
                ShowError("Wpisz samą liczbę, np. 800.");
                return null;
            }

            return _draft with { MouseDpi = dpi };
        };
        FocusWhenReady(input);
    }

    /// <summary>
    /// Render() runs from the constructor too, before the window handle exists — BeginInvoke would throw there.
    /// Before the handle: ActiveControl (WinForms focuses it on show). After: defer past the current layout pass.
    /// </summary>
    private void FocusWhenReady(Control control)
    {
        if (!IsHandleCreated)
        {
            ActiveControl = control;
            return;
        }

        BeginInvoke(() =>
        {
            if (!control.IsDisposed && control.CanFocus)
            {
                control.Focus();
            }
        });
    }

    private void BuildSensitivity()
    {
        var detected = _state.Detected;
        var detectedText = detected.Sensitivity is { } ds
            ? $"Wykryto w CS2: sensitivity {ds.ToString("0.###", CultureInfo.InvariantCulture)}" +
              (detected.ZoomSensitivityRatio is { } dz ? $", zoom_sensitivity_ratio {dz.ToString("0.###", CultureInfo.InvariantCulture)}" : "")
            : "Nie znaleziono configu CS2 na tym komputerze. Wpisz wartość z gry.";
        var detectedLabel = WrapLabel(detectedText, detected.Sensitivity is null ? TrayPopupTheme.ExitText : TrayPopupTheme.Accent, 9.5f);
        detectedLabel.Margin = new Padding(0, 0, 0, 10);
        _body.Controls.Add(detectedLabel);

        var sens = BigTextBox(Format(_draft.Sensitivity), "np. 1.25");
        var zoom = BigTextBox(Format(_draft.ZoomSensitivityRatio ?? 1d), "1");
        zoom.Width = 90;
        var row = Row();
        row.Controls.Add(Caption("sensitivity"));
        row.Controls.Add(sens);
        row.Controls.Add(Caption("zoom ratio"));
        row.Controls.Add(zoom);
        if (detected.Sensitivity is not null)
        {
            var reset = Pill("Użyj wartości z CS2", TrayPopupTheme.Ghost, TrayPopupTheme.Text, 150, height: 32);
            reset.Margin = new Padding(12, 6, 0, 0);
            reset.Click += (_, _) =>
            {
                sens.Text = Format(detected.Sensitivity);
                zoom.Text = Format(detected.ZoomSensitivityRatio ?? 1d);
            };
            row.Controls.Add(reset);
        }

        _body.Controls.Add(row);
        if (detected.CustomAccel == true)
        {
            _body.Controls.Add(WrapLabel("Uwaga: w configu jest włączone m_customaccel (akceleracja). cm/360 nie będzie stałe.", TrayPopupTheme.ExitText, 9f));
        }

        _liveMetrics = WrapLabel("", TrayPopupTheme.Muted, 9f);
        _body.Controls.Add(_liveMetrics);
        void Live() => _liveMetrics!.Text = $"DPI {_draft.MouseDpi?.ToString(CultureInfo.InvariantCulture) ?? "?"} → " +
                                           SetupMath.Describe(_draft.MouseDpi, SetupValidator.TryParseDecimal(sens.Text, out var v) ? v : null, detected.MYaw ?? SetupMath.DefaultMYaw);
        sens.TextChanged += (_, _) => { MarkDirty(); Live(); };
        zoom.TextChanged += (_, _) => MarkDirty();
        Live();
        _collect = () =>
        {
            if (!SetupValidator.TryParseDecimal(sens.Text, out var s))
            {
                ShowError("Wpisz czułość jako liczbę, np. 1.25.");
                return null;
            }

            double? z = string.IsNullOrWhiteSpace(zoom.Text) ? null : SetupValidator.TryParseDecimal(zoom.Text, out var zz) ? zz : double.NaN;
            if (z is double.NaN)
            {
                ShowError("zoom_sensitivity_ratio musi być liczbą (domyślnie 1).");
                return null;
            }

            return _draft with { Sensitivity = s, ZoomSensitivityRatio = z };
        };
    }

    private void BuildPolling()
    {
        var group = Row();
        var buttons = new List<RadioButton>();
        foreach (var hz in SetupValidator.PollingRates)
        {
            var rb = Radio($"{hz} Hz", _draft.MousePollingHz == hz);
            rb.Tag = hz;
            rb.CheckedChanged += (_, _) => MarkDirty();
            buttons.Add(rb);
            group.Controls.Add(rb);
        }

        _body.Controls.Add(group);
        _collect = () => buttons.FirstOrDefault(b => b.Checked)?.Tag is int hz
            ? _draft with { MousePollingHz = hz }
            : Fail("Wybierz polling rate.");
    }

    private void BuildDisplay()
    {
        var radios = new List<RadioButton>();
        foreach (var preset in SetupDisplayPresets.All)
        {
            var rb = Radio(preset.Label, _draft.DisplayPreset == preset.Name);
            rb.Tag = preset.Name;
            rb.Margin = new Padding(0, 0, 0, 4);
            radios.Add(rb);
            _body.Controls.Add(rb);
        }

        var custom = Radio("Własna rozdzielczość", SetupDisplayPresets.Find(_draft.DisplayPreset) is null);
        custom.Tag = SetupDisplayPresets.Custom;
        radios.Add(custom);
        _body.Controls.Add(custom);

        var w = Number(_draft.RenderWidth);
        var h = Number(_draft.RenderHeight);
        var mw = Number(_draft.MonitorWidth);
        var mh = Number(_draft.MonitorHeight);
        var stretched = new CheckBox { Text = "rozciągnięty", Checked = _draft.Stretched, AutoSize = true, ForeColor = TrayPopupTheme.Text, Margin = new Padding(12, 6, 0, 0) };
        var row = Row();
        row.Margin = new Padding(24, 4, 0, 0);
        row.Controls.AddRange([Caption("gra"), w, Caption("×"), h, Caption("monitor"), mw, Caption("×"), mh, stretched]);
        _body.Controls.Add(row);
        void Toggle() => row.Enabled = custom.Checked;
        foreach (var rb in radios)
        {
            rb.CheckedChanged += (_, _) => { MarkDirty(); Toggle(); };
        }

        Toggle();
        _collect = () =>
        {
            var name = radios.FirstOrDefault(r => r.Checked)?.Tag as string ?? SetupDisplayPresets.Native1920x1080;
            return name == SetupDisplayPresets.Custom
                ? _draft with
                {
                    DisplayPreset = name, RenderWidth = (int)w.Value, RenderHeight = (int)h.Value, Stretched = stretched.Checked,
                    MonitorWidth = (int)mw.Value, MonitorHeight = (int)mh.Value
                }
                : _draft.WithDisplayPreset(name);
        };
    }

    private void BuildSteam()
    {
        var linked = _state.SteamLinked;
        var status = linked
            ? $"Połączono: {(_state.SteamName ?? "konto")} ({_state.SteamId}). Nowe mecze importują się same."
            : _state.SteamId is null
                ? "Konto Steam nie jest jeszcze połączone."
                : $"Konto {_state.SteamId}: brakuje {(_state.HasAuthCode ? "" : "kodu uwierzytelniającego")}{(!_state.HasAuthCode && !_state.HasShareCode ? " i " : "")}{(_state.HasShareCode ? "" : "kodu ostatniego meczu")}.";
        var statusLabel = WrapLabel(status, linked ? TrayPopupTheme.Accent : TrayPopupTheme.Text, 10f);
        statusLabel.Margin = new Padding(0, 0, 0, 12);
        _body.Controls.Add(statusLabel);

        var row = Row();
        if (_dashboardUrl is not null)
        {
            var login = Pill(linked ? "Zmień konto w przeglądarce" : "Zaloguj przez Steam", TrayPopupTheme.Accent, TrayPopupTheme.AccentInk, 210, bold: true, height: 38);
            login.Click += (_, _) => OpenUrl(_dashboardUrl.TrimEnd('/') + "/setup?step=steam");
            row.Controls.Add(login);
        }

        if (_openIngestSettings is not null)
        {
            var manual = Pill("Wpisz kody tutaj", TrayPopupTheme.Ghost, TrayPopupTheme.Text, 150, height: 38);
            manual.Click += (_, _) => { _openIngestSettings(); RefreshFromStore(); Render(); };
            row.Controls.Add(manual);
        }

        _body.Controls.Add(row);
        _body.Controls.Add(WrapLabel("Logowanie otworzy panel w przeglądarce (Steam OpenID). Po powrocie ten krok sam się odświeży.", TrayPopupTheme.Muted, 8.5f));
        _collect = null;
    }

    private void BuildImport()
    {
        var modes = new (IngestMode Mode, string Text)[]
        {
            (IngestMode.Auto, "Automatycznie - analiza w tle, powiadomienie gdy gotowe"),
            (IngestMode.Notify, "Najpierw zapytaj - powiadomienie po meczu, analiza po kliknięciu"),
            (IngestMode.Off, "Wyłączony - wgrywam dema ręcznie"),
        };
        var radios = new List<RadioButton>();
        foreach (var (mode, text) in modes)
        {
            var rb = Radio(text, _draft.ImportMode == mode);
            rb.Tag = mode;
            rb.Margin = new Padding(0, 0, 0, 4);
            rb.CheckedChanged += (_, _) => MarkDirty();
            radios.Add(rb);
            _body.Controls.Add(rb);
        }

        var keep = Check("Zachowuj pliki .dem po imporcie (zajmują 100-400 MB na mecz)", _draft.KeepDemo);
        var anon = Check("Anonimizuj innych graczy w bazie (pseudonimy zamiast nicków)", _draft.AnonymizeOthers);
        keep.Margin = new Padding(0, 12, 0, 2);
        _body.Controls.Add(keep);
        _body.Controls.Add(anon);
        _collect = () => _draft with
        {
            ImportMode = radios.FirstOrDefault(r => r.Checked)?.Tag is IngestMode m ? m : IngestMode.Notify,
            KeepDemo = keep.Checked,
            AnonymizeOthers = anon.Checked
        };
    }

    private void BuildSummary()
    {
        var p = _draft;
        var rows = new List<(string, string)>
        {
            ("DPI", p.MouseDpi?.ToString(CultureInfo.InvariantCulture) ?? "—"),
            ("Czułość CS2", Format(p.Sensitivity) is { Length: > 0 } s ? s + (p.ZoomSensitivityRatio is { } z ? $" (zoom {Format(z)})" : "") : "—"),
            ("eDPI · cm/360", SetupMath.Describe(p.MouseDpi, p.Sensitivity, _state.Detected.MYaw ?? SetupMath.DefaultMYaw)),
            ("Polling rate", $"{p.MousePollingHz} Hz"),
            ("Rozdzielczość", $"{p.RenderWidth}×{p.RenderHeight}{(p.Stretched ? " rozciągnięta" : "")} na {p.MonitorWidth}×{p.MonitorHeight}"),
        };
        if (_state.ImportAvailable)
        {
            rows.Add(("Steam", _state.SteamLinked ? $"połączono ({_state.SteamName ?? _state.SteamId})" : "niepołączone (można później)"));
            rows.Add(("Import meczów", p.ImportMode switch { IngestMode.Auto => "automatycznie", IngestMode.Off => "wyłączony", _ => "z powiadomieniem" }));
        }

        var table = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Width = ContentWidth, BackColor = TrayPopupTheme.Surface, Padding = new Padding(16, 12, 16, 12) };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var (k, v) in rows)
        {
            table.Controls.Add(new Label { Text = k, AutoSize = true, ForeColor = TrayPopupTheme.Muted, Margin = new Padding(0, 4, 0, 4) });
            table.Controls.Add(new Label { Text = v, AutoSize = true, ForeColor = TrayPopupTheme.Text, Font = new Font("Segoe UI Semibold", 9.5f), Margin = new Padding(0, 4, 0, 4) });
        }

        _body.Controls.Add(table);
        _collect = null;
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------

    private SetupProfile? Fail(string message)
    {
        ShowError(message);
        return null;
    }

    private void MarkDirty()
    {
        if (_rendering)
        {
            return;
        }

        _dirty = true;
        if (_error is not null)
        {
            _error.Visible = false;
        }
    }

    private static string Format(double? value) => value?.ToString("0.###", CultureInfo.InvariantCulture) ?? "";

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception)
        {
            // No default browser; nothing else to do.
        }
    }

    private Control HelpCard(SetupStep step)
    {
        var card = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Width = ContentWidth - 4,
            BackColor = TrayPopupTheme.Surface, Padding = new Padding(16, 12, 16, 8), Margin = new Padding(0, 6, 0, 0)
        };
        card.Controls.Add(new Label
        {
            Text = step.Id == SetupSteps.Import ? "CO OZNACZAJĄ OPCJE" : "GDZIE TO ZNALEŹĆ?", AutoSize = true, ForeColor = TrayPopupTheme.Accent,
            Font = new Font("Segoe UI Semibold", 8.5f), Margin = new Padding(0, 0, 0, 8)
        });
        foreach (var help in step.Help)
        {
            card.Controls.Add(new Label { Text = help.Title, AutoSize = true, ForeColor = TrayPopupTheme.Text, Font = new Font("Segoe UI Semibold", 9.5f), Margin = new Padding(0, 0, 0, 2) });
            var text = WrapLabel(help.Text, TrayPopupTheme.Muted, 9f, ContentWidth - 40);
            text.Margin = new Padding(0, 0, 0, 8);
            card.Controls.Add(text);
        }

        return card;
    }

    private static Label WrapLabel(string text, Color color, float size, int width = ContentWidth) => new()
    {
        Text = text, AutoSize = true, MaximumSize = new Size(width, 0), ForeColor = color, Font = new Font("Segoe UI", size), Margin = new Padding(0, 0, 0, 6)
    };

    private static Label Caption(string text) => new()
    {
        Text = text, AutoSize = true, ForeColor = TrayPopupTheme.Muted, Margin = new Padding(6, 12, 6, 0)
    };

    private static FlowLayoutPanel Row() => new()
    {
        FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, MaximumSize = new Size(ContentWidth, 0),
        Margin = new Padding(0, 0, 0, 8), BackColor = TrayPopupTheme.Background
    };

    private static TextBox BigTextBox(string text, string placeholder) => new()
    {
        Text = text, PlaceholderText = placeholder, Width = 130, Font = new Font("Segoe UI Semibold", 14f),
        BackColor = TrayPopupTheme.SurfaceAlt, ForeColor = TrayPopupTheme.Text, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0, 0, 0, 0)
    };

    private static NumericUpDown Number(int value) => new()
    {
        Minimum = 320, Maximum = 16384, Value = Math.Clamp(value, 320, 16384), Width = 70,
        BackColor = TrayPopupTheme.SurfaceAlt, ForeColor = TrayPopupTheme.Text, Margin = new Padding(0, 8, 0, 0)
    };

    private static RadioButton Radio(string text, bool isChecked) => new()
    {
        Text = text, Checked = isChecked, AutoSize = true, ForeColor = TrayPopupTheme.Text, Margin = new Padding(0, 4, 14, 4)
    };

    private CheckBox Check(string text, bool isChecked)
    {
        var box = new CheckBox { Text = text, Checked = isChecked, AutoSize = true, ForeColor = TrayPopupTheme.Text, Margin = new Padding(0, 2, 0, 2) };
        box.CheckedChanged += (_, _) => MarkDirty();
        return box;
    }

    private static Button Pill(string text, Color back, Color fore, int width, bool bold = false, int height = 38)
    {
        var button = new Button
        {
            Text = text, Width = width, Height = height, FlatStyle = FlatStyle.Flat, BackColor = back, ForeColor = fore,
            Font = bold ? TrayPopupTheme.SessionButtonFont : TrayPopupTheme.BodyFont, Cursor = Cursors.Hand, Margin = new Padding(8, 0, 0, 0)
        };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = ControlPaint.Light(back, 0.15f);
        void Round()
        {
            if (button.Width <= 0 || button.Height <= 0)
            {
                return;
            }

            using var path = new GraphicsPath();
            var d = TrayPopupTheme.ButtonRadius * 2;
            var r = button.ClientRectangle;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            button.Region?.Dispose();
            button.Region = new Region(path);
        }

        button.Resize += (_, _) => Round();
        Round();
        return button;
    }

    /// <summary>Thin segmented progress bar (done = lime, current = lime outline, todo = grey).</summary>
    private sealed class StepStrip : Control
    {
        public StepStrip()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            BackColor = TrayPopupTheme.Background;
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int Count { get; set; } = 1;

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int Current { get; set; }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            const int gap = 6;
            var w = (Width - gap * (Count - 1)) / (float)Math.Max(1, Count);
            for (var i = 0; i < Count; i++)
            {
                var color = i < Current ? TrayPopupTheme.AccentDeep : i == Current ? TrayPopupTheme.Accent : TrayPopupTheme.Divider;
                using var brush = new SolidBrush(color);
                e.Graphics.FillRectangle(brush, i * (w + gap), 0, w, Height);
            }
        }
    }
}
