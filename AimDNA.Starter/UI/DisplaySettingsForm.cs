namespace AimDNA.Starter;

/// <summary>
/// Edits the in-game resolution / aspect (<see cref="AppSettings.Display"/>). Saved to settings.json and
/// copied into every new session's mouse log metadata; the feature pipeline derives the FOV from it.
/// </summary>
internal sealed class DisplaySettingsForm : Form
{
    private static readonly Color BackgroundColor = Color.FromArgb(22, 24, 30);
    private static readonly Color TextColor = Color.FromArgb(228, 232, 240);
    private static readonly Color MutedTextColor = Color.FromArgb(148, 156, 172);

    private readonly AppSettingsStore _store = new();
    private readonly ComboBox _preset;
    private readonly NumericUpDown _width;
    private readonly NumericUpDown _height;
    private readonly NumericUpDown _monitorWidth;
    private readonly NumericUpDown _monitorHeight;
    private readonly CheckBox _stretched;
    private readonly Label _fovLabel;

    public DisplaySettingsForm()
    {
        Text = $"{AppBranding.Name} — rozdzielczość w grze";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        BackColor = BackgroundColor;
        ForeColor = TextColor;
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(380, 290);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            Padding = new Padding(14),
            BackColor = BackgroundColor
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        _preset = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190 };
        foreach (var name in DisplayProfile.PresetNames)
        {
            _preset.Items.Add(name == DisplayProfile.Custom ? "Własna" : name);
        }

        _width = CreateNumber();
        _height = CreateNumber();
        _monitorWidth = CreateNumber();
        _monitorHeight = CreateNumber();
        _stretched = new CheckBox { Text = "rozciągnięty", AutoSize = true, ForeColor = TextColor };
        _fovLabel = new Label { AutoSize = true, ForeColor = MutedTextColor, MaximumSize = new Size(340, 0) };

        AddRow(layout, "Preset", _preset);
        AddRow(layout, "Rozdzielczość gry W", _width);
        AddRow(layout, "Rozdzielczość gry H", _height);
        AddRow(layout, "Monitor W", _monitorWidth);
        AddRow(layout, "Monitor H", _monitorHeight);
        AddRow(layout, "", _stretched);
        layout.Controls.Add(_fovLabel, 0, layout.RowCount);
        layout.SetColumnSpan(_fovLabel, 2);
        layout.RowCount++;

        var save = new Button { Text = "Zapisz", DialogResult = DialogResult.OK, Width = 90, ForeColor = Color.Black, BackColor = Color.White };
        var cancel = new Button { Text = "Anuluj", DialogResult = DialogResult.Cancel, Width = 90, ForeColor = Color.Black, BackColor = Color.White };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(save);
        layout.Controls.Add(buttons, 0, layout.RowCount);
        layout.SetColumnSpan(buttons, 2);
        layout.RowCount++;
        Controls.Add(layout);
        AcceptButton = save;
        CancelButton = cancel;

        LoadProfile(_store.Load().EffectiveDisplay);
        _preset.SelectedIndexChanged += (_, _) => ApplyPreset();
        foreach (var number in new[] { _width, _height, _monitorWidth, _monitorHeight })
        {
            number.ValueChanged += (_, _) => UpdateFovLabel();
        }

        _stretched.CheckedChanged += (_, _) => UpdateFovLabel();
        save.Click += (_, _) => SaveProfile();
    }

    private void LoadProfile(DisplayProfile profile)
    {
        var index = DisplayProfile.PresetNames.ToList().IndexOf(profile.Preset);
        _preset.SelectedIndex = index < 0 ? DisplayProfile.PresetNames.Count - 1 : index;
        SetFields(profile);
    }

    private void ApplyPreset()
    {
        var name = DisplayProfile.PresetNames[_preset.SelectedIndex];
        if (name != DisplayProfile.Custom)
        {
            SetFields(DisplayProfile.FromPreset(name));
        }

        SetCustomEnabled(name == DisplayProfile.Custom);
    }

    private void SetFields(DisplayProfile profile)
    {
        _width.Value = profile.Width;
        _height.Value = profile.Height;
        _monitorWidth.Value = profile.MonitorWidth;
        _monitorHeight.Value = profile.MonitorHeight;
        _stretched.Checked = profile.Stretched;
        SetCustomEnabled(profile.Preset == DisplayProfile.Custom);
        UpdateFovLabel();
    }

    private void SetCustomEnabled(bool enabled)
    {
        foreach (var control in new Control[] { _width, _height, _monitorWidth, _monitorHeight, _stretched })
        {
            control.Enabled = enabled;
        }
    }

    private DisplayProfile CurrentProfile()
    {
        var name = DisplayProfile.PresetNames[_preset.SelectedIndex];
        return name == DisplayProfile.Custom
            ? DisplayProfile.CreateCustom((int)_width.Value, (int)_height.Value, _stretched.Checked,
                (int)_monitorWidth.Value, (int)_monitorHeight.Value)
            : DisplayProfile.FromPreset(name);
    }

    private void UpdateFovLabel()
    {
        try
        {
            _fovLabel.Text = "FOV w grze: " + CurrentProfile().Describe();
        }
        catch (ArgumentException ex)
        {
            _fovLabel.Text = ex.Message;
        }
    }

    private void SaveProfile()
    {
        try
        {
            var settings = _store.Load();
            settings.Display = CurrentProfile();
            _store.Save(settings);
        }
        catch (ArgumentException ex)
        {
            MessageBox.Show(this, ex.Message, AppBranding.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            DialogResult = DialogResult.None;
        }
    }

    private static NumericUpDown CreateNumber() => new() { Minimum = 200, Maximum = 10000, Width = 90 };

    private static void AddRow(TableLayoutPanel layout, string label, Control control)
    {
        layout.Controls.Add(new Label { Text = label, AutoSize = true, ForeColor = MutedTextColor, Margin = new Padding(0, 6, 0, 0) }, 0, layout.RowCount);
        layout.Controls.Add(control, 1, layout.RowCount);
        layout.RowCount++;
    }
}
