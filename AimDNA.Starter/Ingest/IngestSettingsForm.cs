using System.Diagnostics;
using System.Globalization;
using AimDNA.Ingest;

namespace AimDNA.Starter;

/// <summary>Actions the settings dialog can trigger without closing (implemented by the coordinator).</summary>
internal interface IIngestActions
{
    Task<string> CheckNowAsync(IngestSettingsResult pending);

    string DownloadInCs2();

    void OpenDashboard();

    string QueueSummary();

    int PendingApprovalCount();

    string ApprovePending();
}

/// <summary>Values entered by the user. Secret fields are null when left empty (= keep the stored value).</summary>
internal sealed record IngestSettingsResult(
    IngestSettings Settings,
    ulong? SteamId,
    string? ApiKey,
    string? AuthCode,
    string? LastShareCode,
    bool ClearSteamData);

internal sealed class IngestSettingsForm : Form
{
    private static readonly Color Back = Color.FromArgb(0x09, 0x0E, 0x0B);
    private static readonly Color Surface = Color.FromArgb(0x12, 0x1A, 0x15);
    private static readonly Color TextColorValue = Color.FromArgb(0xEE, 0xF4, 0xEE);
    private static readonly Color Muted = Color.FromArgb(0x8A, 0x99, 0x8F);
    private static readonly Color Accent = Color.FromArgb(0xBF, 0xF2, 0x5A);
    private static readonly Color AccentInk = Color.FromArgb(0x12, 0x18, 0x0D);
    private static readonly Color Good = Color.FromArgb(0xBF, 0xF2, 0x5A);
    private static readonly Color Bad = Color.FromArgb(0xFF, 0x5D, 0x6C);

    private readonly IIngestActions? _actions;
    private readonly IngestSettings _base;
    private readonly ulong? _steamId;
    private readonly TextBox? _apiKey;
    private readonly TextBox _authCode;
    private readonly TextBox _shareCode;
    private readonly Label _shareCodeInfo;
    private readonly Label _status;
    private readonly Panel _body = new() { Dock = DockStyle.Fill, AutoScroll = true };
    private readonly Panel _bar = new() { Dock = DockStyle.Bottom, Height = 52 };
    private readonly Button _approve;
    private bool _clearSteamData;

    private static string ApproveCaption(int pending) =>
        pending > 0 ? $"Zatwierdź oczekujące mecze ({pending})" : "Brak meczów czekających na zatwierdzenie";

    public IngestSettingsForm(
        IngestSettings settings,
        ulong? steamId,
        string? lastShareCode,
        bool hasApiKey,
        bool hasAuthCode,
        string? detectedReplays,
        IIngestActions? actions)
    {
        _base = settings;
        _actions = actions;
        _steamId = steamId;
        _ = detectedReplays;

        Text = $"{AppBranding.Name} — import meczów";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Back;
        ForeColor = TextColorValue;
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(520, 520);
        Controls.Add(_body);
        Controls.Add(_bar);
        _body.BackColor = Back;
        _bar.BackColor = Back;

        var y = 14;
        _body.Controls.Add(new Label
        {
            Text = "SteamID i klucz Web API — ze strony Web. Tu: Game Authentication Code. Demo: jednorazowy gc-login na koncie CS2 (gra zamknięta); potem AimDNA samo pobiera z CDN po wyjściu z gry.",
            AutoSize = false,
            Left = 16, Top = y, Width = 480, Height = 48,
            ForeColor = Muted
        });
        y += 54;

        var source = DescribeSource(settings);
        if (source is not null)
        {
            _body.Controls.Add(new Label
            {
                Text = source.Value.Text, AutoSize = false, Left = 16, Top = y, Width = 480, Height = 20,
                ForeColor = source.Value.Good ? Good : Muted, Font = new Font("Segoe UI Semibold", 8.5f)
            });
            y += 26;
        }

        y = Section("Automatycznie", y);
        _body.Controls.Add(StatusLine("SteamID64", steamId?.ToString(CultureInfo.InvariantCulture) ?? "brak — zaloguj się przez Steam na stronie Web", steamId is not null, y));
        y += 28;
        _body.Controls.Add(StatusLine(
            "Steam Web API",
            hasApiKey ? "zapisany (DPAPI / user-secrets / bridge)" : "brak — dodaj Steam:ApiKey w konfiguracji Web albo poniżej",
            hasApiKey,
            y));
        y += 34;

        if (!hasApiKey)
        {
            _apiKey = SecretBox(y + 20, false);
            AddLabeled("Klucz Steam Web API (tylko gdy brak w konfiguracji)", _apiKey, y, "steamcommunity.com/dev/apikey");
            y += 52;
        }

        y = Section("Wklej ręcznie", y);
        _authCode = SecretBox(y + 20, hasAuthCode);
        AddLabeled("Game Authentication Code", _authCode, y, hasAuthCode ? "zapisany (DPAPI)" : "AAAA-AAAAA-AAAA");
        y += 52;

        var help = new LinkLabel
        {
            Text = "Pobierz kod z pomocy Steam (CS2 → historia meczów) ↗",
            Left = 16, Top = y, Width = 480, Height = 22,
            LinkColor = Accent, ActiveLinkColor = Good, VisitedLinkColor = Accent,
            LinkBehavior = LinkBehavior.HoverUnderline
        };
        help.Links.Add(0, help.Text.Length, SteamHelpLinks.AuthCodeUrl("pl"));
        help.LinkClicked += (_, e) =>
        {
            if (e.Link?.LinkData is string url)
            {
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            }
        };
        _body.Controls.Add(help);
        y += 30;

        _shareCode = TextField(y + 20, lastShareCode ?? "");
        AddLabeled("Ostatni share code (opcjonalnie)", _shareCode, y, "CSGO-… — zwykle ustawiany na stronie Web");
        _shareCodeInfo = new Label { Left = 16, Top = y + 46, Width = 480, Height = 18, ForeColor = Muted, Font = new Font("Segoe UI", 8f) };
        _body.Controls.Add(_shareCodeInfo);
        _shareCode.TextChanged += (_, _) => UpdateShareCodeInfo();
        y += 70;

        _status = new Label
        {
            Left = 16, Top = y, Width = 480, Height = 36,
            ForeColor = Muted,
            Text = actions?.QueueSummary() ?? "Kolejka: pusta."
        };
        _body.Controls.Add(_status);
        y += 40;

        var pending = actions?.PendingApprovalCount() ?? 0;
        _approve = SmallButton(ApproveCaption(pending), 16, y, 480);
        _approve.Enabled = pending > 0;
        _approve.BackColor = pending > 0 ? Accent : Surface;
        _approve.ForeColor = pending > 0 ? AccentInk : TextColorValue;
        _approve.Click += (_, _) =>
        {
            _status.ForeColor = Muted;
            _status.Text = actions?.ApprovePending() ?? "Niedostępne.";
            var left = actions?.PendingApprovalCount() ?? 0;
            _approve.Text = ApproveCaption(left);
            _approve.Enabled = left > 0;
            _approve.BackColor = left > 0 ? Accent : Surface;
            _approve.ForeColor = left > 0 ? AccentInk : TextColorValue;
        };
        y += 38;

        var check = SmallButton("Sprawdź teraz", 16, y, 120);
        check.Click += async (_, _) => await CheckNowAsync(check);
        var dashboard = SmallButton("Dashboard", 144, y, 110);
        dashboard.Click += (_, _) => actions?.OpenDashboard();
        var clear = SmallButton("Usuń dane Steam", 262, y, 130);
        clear.ForeColor = Bad;
        clear.Click += (_, _) =>
        {
            _clearSteamData = true;
            if (_apiKey is not null)
            {
                _apiKey.Text = "";
                _apiKey.PlaceholderText = "zostanie usunięty po zapisaniu";
            }

            _authCode.Text = "";
            _authCode.PlaceholderText = "zostanie usunięty po zapisaniu";
            _status.Text = "Klucz, kod uwierzytelniający i ostatni share code zostaną usunięte po kliknięciu „Zapisz”.";
        };
        y += 42;

        var save = new Button
        {
            Text = "Zapisz", DialogResult = DialogResult.OK, Left = 316, Top = 12, Width = 90, Height = 28,
            ForeColor = AccentInk, BackColor = Accent, FlatStyle = FlatStyle.Flat
        };
        save.FlatAppearance.BorderSize = 0;
        var cancel = new Button
        {
            Text = "Anuluj", DialogResult = DialogResult.Cancel, Left = 414, Top = 12, Width = 90, Height = 28,
            ForeColor = TextColorValue, BackColor = Surface, FlatStyle = FlatStyle.Flat
        };
        cancel.FlatAppearance.BorderSize = 0;
        _bar.Controls.Add(save);
        _bar.Controls.Add(cancel);
        AcceptButton = save;
        CancelButton = cancel;

        _body.AutoScrollMinSize = new Size(0, y);
        var screenHeight = Screen.PrimaryScreen?.WorkingArea.Height ?? 1000;
        var maxClient = (int)(screenHeight * 0.92 / (DeviceDpi / 96.0));
        ClientSize = new Size(520, Math.Min(y + _bar.Height + 8, maxClient));
        UpdateShareCodeInfo();
    }

    private static (string Text, bool Good)? DescribeSource(IngestSettings settings)
    {
        var when = settings.ConfiguredUtc is { } utc ? utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : null;
        return settings.ConfiguredVia switch
        {
            "web" => ($"Dane połączone ze strony Web{(string.IsNullOrWhiteSpace(settings.ConfiguredName) ? "" : " (konto Steam: " + settings.ConfiguredName + ")")}{(when is null ? "" : ", " + when)}", true),
            "tray" => ($"Dane wpisane w tym oknie{(when is null ? "" : ", " + when)}", false),
            _ => null
        };
    }

    public IngestSettingsResult Result()
    {
        var settings = new IngestSettings
        {
            Mode = _base.Mode,
            KeepDemo = _base.KeepDemo,
            AnonymizeOthers = _base.AnonymizeOthers,
            PollMinutes = _base.PollMinutes,
            LogRetentionDays = _base.LogRetentionDays,
            FailedDemoRetentionDays = _base.FailedDemoRetentionDays,
            HeavyStepsOnlyWhenCs2Closed = _base.HeavyStepsOnlyWhenCs2Closed,
            AutoDownloadViaCs2 = _base.AutoDownloadViaCs2,
            ReplaysDirectory = _base.ReplaysDirectory,
            DatabasePath = _base.DatabasePath,
            DashboardUrl = _base.DashboardUrl,
            DashboardLaunchCommand = _base.DashboardLaunchCommand,
            ConfiguredVia = _base.ConfiguredVia,
            ConfiguredUtc = _base.ConfiguredUtc,
            ConfiguredName = _base.ConfiguredName
        };
        return new IngestSettingsResult(
            settings,
            _steamId,
            _apiKey is null || string.IsNullOrWhiteSpace(_apiKey.Text) ? null : _apiKey.Text.Trim(),
            string.IsNullOrWhiteSpace(_authCode.Text) ? null : _authCode.Text.Trim(),
            ShareCode.Normalize(_shareCode.Text),
            _clearSteamData);
    }

    /// <summary>Renders the dialog with sample values (no secrets) to a PNG for documentation.</summary>
    internal static void RenderSample(string pngPath)
    {
        var sample = new IngestSettings
        {
            Mode = IngestMode.Notify, KeepDemo = false, AnonymizeOthers = false,
            ConfiguredVia = "web", ConfiguredName = "DemoGracz", ConfiguredUtc = DateTimeOffset.UtcNow
        };
        using var form = new IngestSettingsForm(
            sample,
            76561198000000001UL,
            "CSGO-qvw6W-pcSuz-UVyRA-4rNyA-UqTiA",
            hasApiKey: true,
            hasAuthCode: true,
            detectedReplays: @"C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Global Offensive\game\csgo\replays",
            actions: null);
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-5000, -5000);
        form.MaximumSize = new Size(4000, 4000);
        form.Show();
        Application.DoEvents();
        form.ClientSize = new Size(form.ClientSize.Width, form._body.AutoScrollMinSize.Height + form._bar.Height);
        Application.DoEvents();
        using var bitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(pngPath))!);
        bitmap.Save(pngPath, System.Drawing.Imaging.ImageFormat.Png);
    }

    private async Task CheckNowAsync(Button button)
    {
        if (_actions is null)
        {
            return;
        }

        button.Enabled = false;
        _status.ForeColor = Muted;
        _status.Text = "Sprawdzam Steam Web API…";
        try
        {
            _status.Text = await _actions.CheckNowAsync(Result());
        }
        catch (Exception ex)
        {
            _status.Text = "Błąd: " + ex.Message;
            _status.ForeColor = Bad;
        }
        finally
        {
            button.Enabled = true;
        }
    }

    private void UpdateShareCodeInfo()
    {
        var text = _shareCode.Text.Trim();
        if (text.Length == 0)
        {
            _shareCodeInfo.ForeColor = Muted;
            _shareCodeInfo.Text = "Bez share code (ze strony Web) nie ruszy sprawdzanie nowych meczów.";
        }
        else if (ShareCode.TryDecode(text, out var data))
        {
            _shareCodeInfo.ForeColor = Good;
            _shareCodeInfo.Text = $"Poprawny kod: mecz {data.MatchId}, rezerwacja {data.ReservationId}.";
        }
        else
        {
            _shareCodeInfo.ForeColor = Bad;
            _shareCodeInfo.Text = "Niepoprawny share code (25 znaków po „CSGO-”).";
        }
    }

    private int Section(string title, int y)
    {
        var line = new Panel { Left = 16, Top = y + 11, Width = 480, Height = 1, BackColor = Color.FromArgb(0x2A, 0x36, 0x30) };
        var label = new Label
        {
            Text = title, AutoSize = true, Left = 16, Top = y, ForeColor = Accent,
            Font = new Font("Segoe UI Semibold", 9f), BackColor = Back
        };
        _body.Controls.Add(line);
        _body.Controls.Add(label);
        label.BringToFront();
        return y + 24;
    }

    private static Label StatusLine(string caption, string value, bool ok, int y) =>
        new()
        {
            Text = $"{caption}: {value}",
            AutoSize = false,
            Left = 16, Top = y, Width = 480, Height = 22,
            ForeColor = ok ? Good : Muted,
            Font = new Font("Segoe UI", 8.5f)
        };

    private void AddLabeled(string caption, Control field, int y, string hint)
    {
        _body.Controls.Add(Caption(caption, 16, y));
        _body.Controls.Add(new Label { Text = hint, AutoSize = true, Left = 260, Top = y + 1, ForeColor = Muted, Font = new Font("Segoe UI", 8f) });
        _ = field;
    }

    private static Label Caption(string text, int left, int top) =>
        new() { Text = text, AutoSize = true, Left = left, Top = top, ForeColor = TextColorValue };

    private static TextBox NewBox(int top, string value) =>
        new()
        {
            Left = 16, Top = top, Width = 480, Text = value,
            BackColor = Surface, ForeColor = TextColorValue, BorderStyle = BorderStyle.FixedSingle
        };

    private TextBox TextField(int top, string value)
    {
        var box = NewBox(top, "");
        box.Text = value;
        _body.Controls.Add(box);
        return box;
    }

    private TextBox SecretBox(int top, bool alreadySaved)
    {
        var box = NewBox(top, "");
        box.UseSystemPasswordChar = true;
        if (alreadySaved)
        {
            box.PlaceholderText = "•••••••• (zostaw puste, aby zachować zapisaną wartość)";
        }

        _body.Controls.Add(box);
        return box;
    }

    private Button SmallButton(string text, int left, int top, int width)
    {
        var button = new Button
        {
            Text = text, Left = left, Top = top, Width = width, Height = 28,
            FlatStyle = FlatStyle.Flat, BackColor = Surface, ForeColor = TextColorValue
        };
        button.FlatAppearance.BorderSize = 0;
        _body.Controls.Add(button);
        return button;
    }
}
