using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace AimDNA.Starter;

internal sealed class TrayPopupForm : Form
{
    private readonly FlowLayoutPanel _root;
    private readonly Label _statusLabel;
    private readonly Panel _statusDot;
    private readonly Label _statRateValue;
    private readonly Label _statTotalValue;
    private readonly Label _statDroppedValue;
    private readonly Button _sessionButton;
    private readonly Image _headerIcon;

    public TrayPopupForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        BackColor = TrayPopupTheme.Background;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = false;
        MinimumSize = new Size(TrayPopupTheme.PopupWidth, 80);
        Width = TrayPopupTheme.PopupWidth;

        _headerIcon = AppTrayIcon.CreateBitmap(20);

        _root = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = TrayPopupTheme.Background,
            Padding = new Padding(16, 14, 16, 14),
            Width = TrayPopupTheme.PopupWidth
        };

        _root.Controls.Add(FullWidth(BuildHeader()));
        _root.Controls.Add(FullWidth(BuildStatusRow(out _statusDot, out _statusLabel)));
        _root.Controls.Add(FullWidth(BuildSessionStats(out _statRateValue, out _statTotalValue, out _statDroppedValue)));

        _sessionButton = CreatePillButton("Start sesji", TrayPopupTheme.Accent, TrayPopupTheme.AccentInk, bold: true, height: 42);
        _sessionButton.Width = ContentWidth();
        _sessionButton.Font = TrayPopupTheme.SessionButtonFont;
        _sessionButton.Margin = new Padding(0, 6, 0, 10);
        _sessionButton.Click += (_, _) => SessionToggleRequested?.Invoke(this, EventArgs.Empty);
        _root.Controls.Add(_sessionButton);

        _root.Controls.Add(FullWidth(CreateDivider()));
        _root.Controls.Add(FullWidth(BuildActions()));

        Controls.Add(_root);

        Deactivate += OnDeactivate;
        Resize += (_, _) => ApplyRoundedRegion();
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                Hide();
            }
        };

        UpdateSessionStats(null, null, null);
        Relayout();
    }

    public event EventHandler? HiddenByDeactivate;

    public event EventHandler? SessionToggleRequested;
#pragma warning disable CS0067 // Retained for RawInputHostForm wiring; tray UI no longer exposes these tools.
    public event EventHandler? ParseDemoGoRequested;
    public event EventHandler? FuseDataRequested;
    public event EventHandler? ReactionTimePipelineRequested;
    public event EventHandler? BehavioralProfileRequested;
    public event EventHandler? ChooseLogsDirectoryRequested;
    public event EventHandler? ConfigureSteamIdRequested;
    public event EventHandler? OpenGsiConfigRequested;
#pragma warning restore CS0067
    public event EventHandler? IngestSettingsRequested;
    public event EventHandler? SetupWizardRequested;
    public event EventHandler? OpenDashboardRequested;
    public event EventHandler? OpenLogsFolderRequested;
    public event EventHandler? ExitRequested;

    /// <summary>Always on — no tray toggle. Setter kept for host compatibility.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool AutoMode
    {
        get => true;
        set { /* always on */ }
    }

    /// <summary>Always on — no tray toggle. Setter kept for host compatibility.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool RequireForeground
    {
        get => true;
        set { /* always on */ }
    }

    // Kept so existing host wiring compiles; UI no longer raises these.
    public event EventHandler? AutoModeChanged
    {
        add { }
        remove { }
    }

    public event EventHandler? RequireForegroundChanged
    {
        add { }
        remove { }
    }

    public void UpdateStatus(string statusText, bool isRecording)
    {
        _statusLabel.Text = statusText;
        _statusDot.Tag = isRecording ? TrayPopupTheme.Danger : TrayPopupTheme.Success;
        _statusDot.Invalidate();
        _sessionButton.Text = isRecording ? "Stop sesji" : "Start sesji";
        _sessionButton.BackColor = isRecording ? TrayPopupTheme.Danger : TrayPopupTheme.Accent;
        _sessionButton.ForeColor = isRecording ? Color.White : TrayPopupTheme.AccentInk;
        ApplyButtonRegion(_sessionButton, TrayPopupTheme.ButtonRadius);
    }

    public void UpdateSessionStats(string? ratePerSec, string? totalSamples, string? dropped)
    {
        _statRateValue.Text = ratePerSec ?? "—";
        _statTotalValue.Text = totalSamples ?? "—";
        _statDroppedValue.Text = dropped ?? "—";
    }

    public void Relayout()
    {
        _root.Width = TrayPopupTheme.PopupWidth;
        _root.PerformLayout();
        var height = Math.Max(_root.PreferredSize.Height, 120);
        ClientSize = new Size(TrayPopupTheme.PopupWidth, height);
        ApplyRoundedRegion();
    }

    /// <summary>Renders the popup with sample status to a PNG for documentation.</summary>
    internal static void RenderSample(string pngPath)
    {
        using var form = new TrayPopupForm();
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-5000, -5000);
        form.UpdateStatus("Idle · AUTO · GSI: brak danych", isRecording: false);
        form.UpdateSessionStats(null, null, null);
        form.Relayout();
        form.Show();
        Application.DoEvents();
        using var bitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(pngPath))!);
        bitmap.Save(pngPath, System.Drawing.Imaging.ImageFormat.Png);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            const int WsExToolwindow = 0x00000080;
            var cp = base.CreateParams;
            cp.ExStyle |= WsExToolwindow;
            return cp;
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _headerIcon.Dispose();
        base.OnFormClosed(e);
    }

    private void OnDeactivate(object? sender, EventArgs e)
    {
        if (!Visible)
        {
            return;
        }

        Hide();
        HiddenByDeactivate?.Invoke(this, EventArgs.Empty);
    }

    private int ContentWidth() => TrayPopupTheme.PopupWidth - _root.Padding.Horizontal;

    private Control FullWidth(Control control)
    {
        control.Width = ContentWidth();
        return control;
    }

    private Control BuildHeader()
    {
        var header = new Panel
        {
            Height = 40,
            Margin = new Padding(0, 0, 0, 10),
            BackColor = TrayPopupTheme.Background
        };

        var icon = new PictureBox
        {
            Image = _headerIcon,
            SizeMode = PictureBoxSizeMode.CenterImage,
            Size = new Size(22, 22),
            Location = new Point(0, 4)
        };

        var title = new Label
        {
            Text = AppBranding.Name,
            ForeColor = TrayPopupTheme.Text,
            Font = TrayPopupTheme.TitleFont,
            AutoSize = true,
            Location = new Point(30, 0)
        };

        var subtitle = new Label
        {
            Text = "Mouse Telemetry",
            ForeColor = TrayPopupTheme.Muted,
            Font = TrayPopupTheme.SubtitleFont,
            AutoSize = true,
            Location = new Point(31, 22)
        };

        var closeButton = CreatePillButton("×", TrayPopupTheme.Ghost, TrayPopupTheme.Muted, height: 26);
        closeButton.Width = 28;
        closeButton.Font = new Font("Segoe UI", 11f);
        closeButton.Click += (_, _) => Hide();
        header.Resize += (_, _) => closeButton.Location = new Point(header.ClientSize.Width - closeButton.Width, 2);

        header.Controls.Add(icon);
        header.Controls.Add(title);
        header.Controls.Add(subtitle);
        header.Controls.Add(closeButton);
        return header;
    }

    private static Control BuildStatusRow(out Panel statusDot, out Label statusLabel)
    {
        var row = new Panel
        {
            Height = 22,
            Margin = new Padding(0, 0, 0, 8),
            BackColor = TrayPopupTheme.Background
        };

        var dot = new Panel
        {
            Size = new Size(10, 10),
            Location = new Point(1, 6),
            BackColor = TrayPopupTheme.Background
        };
        dot.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var brush = new SolidBrush(dot.Tag is Color c ? c : TrayPopupTheme.Success);
            e.Graphics.FillEllipse(brush, 0, 0, dot.Width - 1, dot.Height - 1);
        };
        dot.Tag = TrayPopupTheme.Success;
        statusDot = dot;

        statusLabel = new Label
        {
            AutoSize = true,
            ForeColor = TrayPopupTheme.Muted,
            Font = TrayPopupTheme.SmallFont,
            Text = "Idle",
            Location = new Point(18, 3)
        };

        row.Controls.Add(statusDot);
        row.Controls.Add(statusLabel);
        return row;
    }

    private Control BuildSessionStats(out Label rate, out Label total, out Label dropped)
    {
        var card = new Panel
        {
            Height = 52,
            Margin = new Padding(0, 0, 0, 4),
            BackColor = TrayPopupTheme.Surface,
            Padding = new Padding(10, 8, 10, 8)
        };
        ApplyPanelRegion(card, 12);

        rate = CreateStatValue("—");
        total = CreateStatValue("—");
        dropped = CreateStatValue("—");

        var rateCol = StatColumn("Próbki/s", rate);
        var totalCol = StatColumn("Próbki", total);
        var dropCol = StatColumn("Utracone", dropped);

        void LayoutStats(object? sender, EventArgs e)
        {
            var w = card.ClientSize.Width / 3;
            rateCol.SetBounds(0, 0, w, card.ClientSize.Height);
            totalCol.SetBounds(w, 0, w, card.ClientSize.Height);
            dropCol.SetBounds(w * 2, 0, card.ClientSize.Width - w * 2, card.ClientSize.Height);
            ApplyPanelRegion(card, 12);
        }

        card.Controls.Add(rateCol);
        card.Controls.Add(totalCol);
        card.Controls.Add(dropCol);
        card.Resize += LayoutStats;
        LayoutStats(null, EventArgs.Empty);
        return card;
    }

    private static Panel StatColumn(string caption, Label value)
    {
        var col = new Panel { BackColor = TrayPopupTheme.Surface };
        value.Location = new Point(0, 14);
        value.Width = 100;
        var cap = new Label
        {
            Text = caption,
            ForeColor = TrayPopupTheme.Muted,
            Font = TrayPopupTheme.StatCaptionFont,
            AutoSize = true,
            Location = new Point(0, 0)
        };
        col.Controls.Add(cap);
        col.Controls.Add(value);
        return col;
    }

    private static Label CreateStatValue(string text) =>
        new()
        {
            Text = text,
            ForeColor = TrayPopupTheme.Text,
            Font = TrayPopupTheme.StatValueFont,
            AutoSize = true
        };

    private Control BuildActions()
    {
        var panel = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Margin = new Padding(0, 2, 0, 0),
            Width = ContentWidth(),
            BackColor = TrayPopupTheme.Background
        };

        AddAction(panel, "Kreator ustawień", () =>
        {
            Hide();
            SetupWizardRequested?.Invoke(this, EventArgs.Empty);
        });

        if (!AppCapabilities.LoggerOnly)
        {
            AddAction(panel, "Import meczów", () => IngestSettingsRequested?.Invoke(this, EventArgs.Empty));
            AddAction(panel, "Dashboard", () =>
            {
                Hide();
                OpenDashboardRequested?.Invoke(this, EventArgs.Empty);
            });
        }

        AddAction(panel, "Folder logów", () =>
        {
            OpenLogsFolderRequested?.Invoke(this, EventArgs.Empty);
        });
        AddAction(panel, "Ekran", () =>
        {
            Hide();
            using var dialog = new DisplaySettingsForm();
            dialog.ShowDialog();
        });

        var exit = CreatePillButton("Wyjdź", TrayPopupTheme.Ghost, TrayPopupTheme.ExitText, height: 34);
        exit.Width = ContentWidth();
        exit.Margin = new Padding(0, 8, 0, 0);
        exit.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);
        panel.Controls.Add(exit);

        return panel;
    }

    private void AddAction(FlowLayoutPanel panel, string text, Action onClick)
    {
        var button = CreatePillButton(text, TrayPopupTheme.Ghost, TrayPopupTheme.Text, height: 34);
        button.Width = ContentWidth();
        button.Margin = new Padding(0, 0, 0, 6);
        button.Font = TrayPopupTheme.BodyFont;
        button.Click += (_, _) => onClick();
        panel.Controls.Add(button);
    }

    private static Control CreateDivider() =>
        new Panel
        {
            Height = 1,
            Margin = new Padding(0, 4, 0, 8),
            BackColor = TrayPopupTheme.Divider
        };

    private void ApplyRoundedRegion()
    {
        var rect = ClientRectangle;
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        var radius = TrayPopupTheme.CornerRadius;
        using var path = RoundedRect(rect, radius);
        Region?.Dispose();
        Region = new Region(path);
    }

    private static Button CreatePillButton(
        string text,
        Color background,
        Color foreground,
        bool bold = false,
        int height = 34)
    {
        var button = new Button
        {
            Text = text,
            Height = height,
            FlatStyle = FlatStyle.Flat,
            BackColor = background,
            ForeColor = foreground,
            Font = bold ? TrayPopupTheme.SessionButtonFont : TrayPopupTheme.BodyFont,
            Cursor = Cursors.Hand,
            FlatAppearance = { BorderSize = 0, MouseOverBackColor = Blend(background, Color.White, 0.08f), MouseDownBackColor = Blend(background, Color.Black, 0.12f) },
            Margin = new Padding(0),
            TextAlign = ContentAlignment.MiddleCenter
        };
        button.Resize += (_, _) => ApplyButtonRegion(button, TrayPopupTheme.ButtonRadius);
        ApplyButtonRegion(button, TrayPopupTheme.ButtonRadius);
        return button;
    }

    private static void ApplyButtonRegion(Button button, int radius)
    {
        if (button.Width <= 0 || button.Height <= 0)
        {
            return;
        }

        using var path = RoundedRect(button.ClientRectangle, radius);
        button.Region?.Dispose();
        button.Region = new Region(path);
    }

    private static void ApplyPanelRegion(Panel panel, int radius)
    {
        if (panel.Width <= 0 || panel.Height <= 0)
        {
            return;
        }

        using var path = RoundedRect(panel.ClientRectangle, radius);
        panel.Region?.Dispose();
        panel.Region = new Region(path);
    }

    private static GraphicsPath RoundedRect(Rectangle rect, int radius)
    {
        var path = new GraphicsPath();
        var d = Math.Max(2, radius * 2);
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static Color Blend(Color a, Color b, float amount)
    {
        amount = Math.Clamp(amount, 0f, 1f);
        return Color.FromArgb(
            (int)(a.R + (b.R - a.R) * amount),
            (int)(a.G + (b.G - a.G) * amount),
            (int)(a.B + (b.B - a.B) * amount));
    }
}
