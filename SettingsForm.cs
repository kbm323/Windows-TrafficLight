using System.Globalization;

namespace TrafficLight;

internal sealed class SettingsForm : Form
{
    private readonly Dictionary<Control, string> labels = new();
    private readonly ComboBox presets = Choices();
    private readonly ComboBox order = Choices();
    private readonly ComboBox language = Choices();
    private readonly NumericUpDown diameter = Number(8, 24);
    private readonly NumericUpDown gap = Number(2, 32);
    private readonly NumericUpDown horizontal = Number(-28, 28);
    private readonly NumericUpDown vertical = Number(-16, 16);
    private readonly Label centerDistance = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly CheckBox allowOnly = new() { AutoSize = true };
    private readonly CheckBox startup = new() { AutoSize = true };
    private readonly TextBox allow = ProcessBox();
    private readonly TextBox exclude = ProcessBox();
    private readonly Panel preview = new() { Dock = DockStyle.Fill, Height = 58 };
    private readonly ToolTip tips = new();
    private readonly Preferences original;
    private readonly Func<Preferences, bool, bool> save;
    private CultureInfo culture;
    private Rectangle sampleBounds;
    private LightButton[] sampleButtons = [];
    private bool updating;

    public SettingsForm(Preferences original, bool startsWithWindows, bool isTesting,
        Func<Preferences, bool, bool> save)
    {
        this.original = original;
        this.save = save;
        culture = Texts.CultureFor(original.Language);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(520, 485);
        MinimumSize = new Size(450, 445);
        StartPosition = FormStartPosition.CenterScreen;
        ShowIcon = false;
        MinimizeBox = false;
        MaximizeBox = false;

        var tabs = new TabControl { Dock = DockStyle.Fill };
        var appearance = AddTab(tabs, "Appearance");
        var apps = AddTab(tabs, "Apps");
        var general = AddTab(tabs, "General");
        AddRow(appearance, "Preview", preview);
        AddRow(appearance, "Preset", presets);
        AddRow(appearance, "Diameter", diameter);
        AddRow(appearance, "Gap", gap);
        AddRow(appearance, "Centers", centerDistance);
        AddRow(appearance, "Horizontal", horizontal);
        AddRow(appearance, "Vertical", vertical);
        AddRow(appearance, "Order", order);
        AddNote(appearance, "Units");
        AddNote(appearance, "Fit");

        AddNote(apps, "ProcessHint");
        AddWide(apps, Labeled(allowOnly, "AllowOnly"));
        AddRow(apps, "Allow", allow);
        AddRow(apps, "Exclude", exclude);
        AddNote(apps, "ExcludeWins");

        AddRow(general, "Language", language);
        startup.Checked = startsWithWindows;
        startup.Enabled = !isTesting;
        AddWide(general, Labeled(startup, "StartWindows"));

        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
        var cancel = Labeled(new Button { AutoSize = true }, "Cancel");
        var apply = Labeled(new Button { AutoSize = true }, "Save");
        cancel.Click += (_, _) => Close();
        actions.Controls.Add(cancel);
        actions.Controls.Add(apply);
        Controls.Add(tabs);
        Controls.Add(actions);
        AcceptButton = apply;
        CancelButton = cancel;

        allowOnly.Checked = original.AllowOnly;
        allow.Text = original.Allow;
        exclude.Text = original.Exclude;
        Translate(original.Language, (int)original.Design.Order, 3);
        SetDesign(original.Design);
        preview.Paint += (_, args) => DrawPreview(args.Graphics);
        preview.MouseMove += (_, args) => UpdatePreviewTip(args.Location);
        preview.Resize += (_, _) => preview.Invalidate();
        foreach (var input in new[] { diameter, gap, horizontal, vertical })
            input.ValueChanged += (_, _) => UpdateDesign();
        order.SelectedIndexChanged += (_, _) => UpdateDesign();
        presets.SelectedIndexChanged += (_, _) =>
        {
            if (updating) return;
            var design = presets.SelectedIndex switch
            {
                0 => CaptionDesign.Default,
                1 => CaptionDesign.Wide,
                2 => CaptionDesign.Original,
                _ => null,
            };
            if (design != null) SetDesign(design);
        };
        language.SelectedIndexChanged += (_, _) =>
        {
            if (!updating) Translate(SelectedLanguage(), order.SelectedIndex, presets.SelectedIndex);
        };
        apply.Click += (_, _) =>
        {
            if (!save(original with
            {
                Design = CurrentDesign(),
                Language = SelectedLanguage(),
                AllowOnly = allowOnly.Checked,
                Allow = allow.Text,
                Exclude = exclude.Text,
            }, startup.Checked)) return;
            Close();
        };
    }

    private static ComboBox Choices() => new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private static NumericUpDown Number(int min, int max) => new()
        { Minimum = min, Maximum = max, Anchor = AnchorStyles.Left, Width = 100 };
    private static TextBox ProcessBox() => new()
        { Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Height = 75, MaxLength = 4000 };

    private T Labeled<T>(T control, string key) where T : Control
    {
        labels[control] = key;
        return control;
    }

    private TableLayoutPanel AddTab(TabControl tabs, string key)
    {
        var page = Labeled(new TabPage { UseVisualStyleBackColor = true }, key);
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(12),
            ColumnCount = 2, GrowStyle = TableLayoutPanelGrowStyle.AddRows };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        page.Controls.Add(grid);
        tabs.TabPages.Add(page);
        return grid;
    }

    private void AddRow(TableLayoutPanel grid, string key, Control input)
    {
        int row = grid.RowCount++;
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.Controls.Add(Labeled(new Label { AutoSize = true, Anchor = AnchorStyles.Left }, key), 0, row);
        input.Tag = key;
        grid.Controls.Add(input, 1, row);
    }

    private static void AddWide(TableLayoutPanel grid, Control content)
    {
        int row = grid.RowCount++;
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.Controls.Add(content, 0, row);
        grid.SetColumnSpan(content, 2);
    }

    private void AddNote(TableLayoutPanel grid, string key) =>
        AddWide(grid, Labeled(new Label { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(3, 8, 3, 2) }, key));

    private void Translate(string selected, int selectedOrder, int selectedPreset)
    {
        updating = true;
        culture = Texts.CultureFor(selected);
        Text = $"{Texts.Product} · {T("Settings")}";
        foreach (var (control, key) in labels) control.Text = T(key);
        foreach (var control in new Control[] { preview, presets, diameter, gap, horizontal, vertical, order, allow, exclude, language })
            if (control.Tag is string key) control.AccessibleName = T(key);
        Refill(language, selected switch { "ko" => 1, "en" => 2, _ => 0 }, T("Automatic"), "한국어", "English");
        Refill(order, selectedOrder, T("WindowsOrder"), T("MacOrder"), T("ReverseOrder"));
        Refill(presets, selectedPreset, T("Windhawk"), T("Wide"), T("Original"), T("Custom"));
        updating = false;
        preview.Invalidate();
    }

    private static void Refill(ComboBox input, int index, params string[] items)
    {
        input.Items.Clear();
        input.Items.AddRange(items);
        input.SelectedIndex = Math.Max(0, index);
    }

    private string T(string key) => Texts.Get(key, culture);
    private string SelectedLanguage() => language.SelectedIndex switch { 1 => "ko", 2 => "en", _ => "auto" };
    private CaptionDesign CurrentDesign() => new((int)diameter.Value, (int)gap.Value,
        (int)horizontal.Value, (int)vertical.Value, (ButtonOrder)Math.Max(0, order.SelectedIndex));

    private void SetDesign(CaptionDesign design)
    {
        updating = true;
        diameter.Value = design.Diameter;
        gap.Value = design.Gap;
        horizontal.Value = design.Horizontal;
        vertical.Value = design.Vertical;
        order.SelectedIndex = (int)design.Order;
        updating = false;
        UpdateDesign();
    }

    private void UpdateDesign()
    {
        if (updating) return;
        var design = CurrentDesign();
        updating = true;
        presets.SelectedIndex = design == CaptionDesign.Default ? 0 :
            design == CaptionDesign.Wide ? 1 : design == CaptionDesign.Original ? 2 : 3;
        centerDistance.Text = $"{design.Diameter + design.Gap} px";
        updating = false;
        preview.Invalidate();
    }

    private void DrawPreview(Graphics graphics)
    {
        if (preview.Width < 10 || preview.Height < 10) return;
        float scale = preview.DeviceDpi / 96f;
        int width = Math.Min(preview.Width, (int)(170 * scale));
        int height = Math.Min(preview.Height, (int)(42 * scale));
        sampleBounds = new Rectangle(preview.Width - width, (preview.Height - height) / 2, width, height);
        var state = new OverlayState(true, new Native.RECT(0, 0, width, height), SystemColors.Window,
            true, false, true, true, false, 0, scale, false, CurrentDesign());
        sampleButtons = TrafficLightRenderer.Layout(state);
        using var image = TrafficLightRenderer.Render(state, sampleButtons, -1, false);
        graphics.DrawImageUnscaled(image, sampleBounds.Location);
        graphics.DrawRectangle(SystemPens.ControlDark, sampleBounds.X, sampleBounds.Y, width - 1, height - 1);
    }

    private void UpdatePreviewTip(Point point)
    {
        string text = "";
        var local = new Point(point.X - sampleBounds.X, point.Y - sampleBounds.Y);
        foreach (var button in sampleButtons)
        {
            if (!button.HitTest(local, 0)) continue;
            text = T(button.Kind switch { ButtonKind.Close => "Close", ButtonKind.Minimize => "Minimize", _ => "Maximize" });
            break;
        }
        if (tips.GetToolTip(preview) != text) tips.SetToolTip(preview, text);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) tips.Dispose();
        base.Dispose(disposing);
    }
}
