using XrayDesktop.Diagnostics;

namespace XrayDesktop.UI;

internal sealed partial class MainForm
{
    private readonly Label statusDot = new() { Text = "●", AutoSize = true, Font = new Font("Segoe UI", 30f), Margin = new Padding(0, 0, 10, 0) };
    private readonly Label statusTitle = new() { AutoSize = true, Font = new Font("Segoe UI", 20f, FontStyle.Bold), MaximumSize = new Size(440, 0), Margin = new Padding(0) };
    private readonly Label statusDetail = new() { AutoSize = true, ForeColor = SystemColors.GrayText, MaximumSize = new Size(440, 0), Margin = new Padding(2, 0, 0, 0) };
    private readonly Button connectButton = new() { Dock = DockStyle.Top, Height = 58, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 13f, FontStyle.Bold), Margin = new Padding(0, 14, 0, 14), UseVisualStyleBackColor = false };
    private readonly ComboBox profiles = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = "Profile" };
    private readonly Button addButton = new() { Text = "Add ▾", AutoSize = true, AccessibleName = "Add a profile" };
    private readonly Button moreButton = new() { Text = "More ▾", AutoSize = true, AccessibleName = "More profile actions" };
    private readonly Button switchButton = new() { AutoSize = true, Visible = false, UseMnemonic = false, Margin = new Padding(0, 10, 0, 0) };
    private readonly ContextMenuStrip addMenu = new(), moreMenu = new();
    private readonly ToolStripMenuItem fastestItem = new("Find the fastest server"), updateItem = new("Update subscriptions"), removeSubscriptionItem = new("Remove this subscription…");
    private readonly ToolStripMenuItem editItem = new("Edit configuration…"), renameItem = new("Rename…"), removeItem = new("Remove profile…"), reviewItem = new("Review Windows proxy…");
    private readonly Label profileHint = new() { AutoSize = true, ForeColor = SystemColors.GrayText, MaximumSize = new Size(520, 0), Margin = new Padding(0, 8, 0, 0), UseMnemonic = false };
    private readonly Panel errorPanel = new() { Dock = DockStyle.Top, AutoSize = true, Visible = false, Padding = new Padding(10), BackColor = Color.FromArgb(253, 231, 233) };
    private readonly Label errorText = new() { AutoSize = true, MaximumSize = new Size(640, 0), ForeColor = Color.Black, UseMnemonic = false };
    private readonly Panel recoveryPanel = new() { Dock = DockStyle.Top, AutoSize = true, Visible = false, Padding = new Padding(10), BackColor = Color.FromArgb(255, 244, 206) };
    private readonly Label recoveryText = new() { AutoSize = true, MaximumSize = new Size(640, 0), ForeColor = Color.Black, UseMnemonic = false };
    private readonly Button restoreButton = new() { Text = "Restore my previous settings", AutoSize = true };
    private readonly Button cancel = new() { Text = "Cancel", AutoSize = true, Visible = false, Margin = new Padding(0, 4, 0, 4) };
    private readonly TabControl tabs = new() { Dock = DockStyle.Fill };
    private readonly TabPage connectTab = new("Connect"), logTab = new("Logs"), diagnosticTab = new("Diagnostics"), settingsTab = new("Settings");
    private readonly ToolTip tips = new() { AutoPopDelay = 15000, InitialDelay = 400, ReshowDelay = 100, ShowAlways = true };
    private readonly TextBox logs = new() { Multiline = true, ReadOnly = true, WordWrap = false, ScrollBars = ScrollBars.Both, Dock = DockStyle.Fill, Font = new Font(FontFamily.GenericMonospace, 9) };
    private readonly FlowLayoutPanel logBar = Bar(), settingsBar = Bar();
    private readonly CheckBox autoStart = new() { Text = "Start with Windows, hidden in the notification area", AutoSize = true };
    private readonly CheckBox connectOnOpen = new() { Text = "Connect when the app opens", AutoSize = true };
    private readonly CheckBox minimizeToTray = new() { Text = "Hide to the notification area when minimized", AutoSize = true };
    private readonly CheckBox rememberWindow = new() { Text = "Remember window location and size", AutoSize = true, Checked = true };
    private readonly CheckBox autoScroll = new() { Text = "Auto-scroll logs", AutoSize = true, Checked = true };

    private void BuildLayout()
    {
        Text = $"{Bootstrap.ProductName} {Bootstrap.Version}"; Icon = StatusIcons.App; StartPosition = FormStartPosition.CenterScreen;
        AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(640, 520); Size = new Size(720, 640);
        BuildMenus();
        connectTab.Controls.Add(BuildConnectPage());
        BuildLogTab();
        diagnosticTab.Controls.Add(diagnostics);
        diagnostics.RunRequested += async scope => await RunAsync(token => RunDiagnosticsAsync(scope, token));
        diagnostics.SavePreferencesRequested += async () => await RunAsync(SaveProbePreferencesAsync);
        diagnostics.ReportRequested += async () => await RunAsync(diagnostics.PreviewReport);
        BuildSettingsTab();
        tabs.TabPages.AddRange([connectTab, logTab, diagnosticTab, settingsTab]);

        var content = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10), ColumnCount = 1, RowCount = 2 };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        content.Controls.Add(BuildBanners(), 0, 0); content.Controls.Add(tabs, 0, 1);
        content.SizeChanged += (_, _) =>
        {
            var width = Math.Max(160, content.ClientSize.Width - content.Padding.Horizontal - 24);
            errorText.MaximumSize = recoveryText.MaximumSize = new Size(width, 0);
        };
        Controls.Add(content);
        AcceptDroppedFiles(this);
    }

    private TableLayoutPanel BuildBanners()
    {
        var troubleshoot = new Button { Text = "Run diagnostics", AutoSize = true };
        troubleshoot.Click += async (_, _) => { tabs.SelectedTab = diagnosticTab; await RunAsync(token => RunDiagnosticsAsync(DiagnosticScope.Local, token)); };
        var openLogs = new Button { Text = "Open logs", AutoSize = true };
        openLogs.Click += (_, _) => tabs.SelectedTab = logTab;
        var dismiss = new Button { Text = "Dismiss", AutoSize = true };
        dismiss.Click += (_, _) => { lastError = null; Render(); };
        FillBanner(errorPanel, errorText, troubleshoot, openLogs, dismiss);
        restoreButton.Click += async (_, _) => await RunAsync(_ => RestoreProxyAsync());
        var review = new Button { Text = "Review…", AutoSize = true };
        review.Click += async (_, _) => await RunAsync(_ => ReviewProxyAsync());
        FillBanner(recoveryPanel, recoveryText, restoreButton, review);
        cancel.Click += (_, _) => operation?.Cancel();

        var banners = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Margin = new Padding(0) };
        banners.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        banners.Controls.Add(errorPanel, 0, 0); banners.Controls.Add(recoveryPanel, 0, 1); banners.Controls.Add(cancel, 0, 2);
        return banners;
    }
    private static void FillBanner(Panel panel, Label text, params Control[] buttons)
    {
        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 6, 0, 0) };
        actions.Controls.AddRange(buttons);
        var layout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = 2 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.Controls.Add(text, 0, 0); layout.Controls.Add(actions, 0, 1);
        panel.Controls.Add(layout);
    }

    private Panel BuildConnectPage()
    {
        var card = new TableLayoutPanel { Width = 540, AutoSize = true, ColumnCount = 1, Padding = new Padding(0, 24, 0, 0) };
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var titleStack = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        titleStack.Controls.AddRange([statusTitle, statusDetail]);
        var statusRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0), Anchor = AnchorStyles.Left };
        statusRow.Controls.AddRange([statusDot, titleStack]);
        connectButton.FlatAppearance.BorderSize = 0;
        connectButton.Click += async (_, _) => await ConnectOrCancelAsync();
        switchButton.Click += async (_, _) => await RunAsync(SwitchAsync);
        profiles.SelectedIndexChanged += async (_, _) => await SelectProfileAsync();
        var row = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, Margin = new Padding(0) };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.Controls.Add(new Label { Text = "Profile", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 8, 0) }, 0, 0);
        row.Controls.Add(profiles, 1, 0); row.Controls.Add(addButton, 2, 0); row.Controls.Add(moreButton, 3, 0);
        addButton.Click += (_, _) => addMenu.Show(addButton, new Point(0, addButton.Height));
        moreButton.Click += (_, _) => moreMenu.Show(moreButton, new Point(0, moreButton.Height));
        card.Controls.Add(statusRow, 0, 0); card.Controls.Add(connectButton, 0, 1); card.Controls.Add(row, 0, 2);
        card.Controls.Add(switchButton, 0, 3); card.Controls.Add(profileHint, 0, 4);
        var viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        viewport.Controls.Add(card);
        viewport.Resize += (_, _) => card.Left = Math.Max(0, (viewport.ClientSize.Width - card.Width) / 2);
        tips.SetToolTip(profiles, "The profile used when you click Connect.");
        return viewport;
    }

    private void BuildMenus()
    {
        addMenu.Items.Add("Paste link from clipboard", null, async (_, _) => await RunAsync(PasteAsync));
        addMenu.Items.Add("Import file…", null, async (_, _) => await RunAsync(ImportAsync));
        addMenu.Items.Add("Create manually…", null, async (_, _) => await RunAsync(NewAsync));
        moreMenu.Items.AddRange([fastestItem, updateItem, new ToolStripSeparator(), editItem, renameItem, removeItem, removeSubscriptionItem, new ToolStripSeparator(), reviewItem]);
        fastestItem.Click += async (_, _) => await RunAsync(FindFastestAsync);
        updateItem.Click += async (_, _) => await RunAsync(UpdateSubscriptionsAsync);
        editItem.Click += async (_, _) => await RunAsync(EditAsync);
        renameItem.Click += async (_, _) => await RunAsync(RenameAsync);
        removeItem.Click += async (_, _) => await RunAsync(RemoveAsync);
        removeSubscriptionItem.Click += async (_, _) => await RunAsync(RemoveSubscriptionAsync);
        reviewItem.Click += async (_, _) => await RunAsync(_ => ReviewProxyAsync());
    }

    private void BuildLogTab()
    {
        logBar.Dock = DockStyle.Bottom; logTab.Controls.Add(logs); logTab.Controls.Add(logBar);
        AddButton(logBar, "Find…", _ => { FindLog(); return Task.CompletedTask; });
        AddButton(logBar, "Clear", _ => { session.Log.Clear(); logs.Clear(); displayedLines = 0; return Task.CompletedTask; });
        AddButton(logBar, "Copy…", _ => { CopyLogs(); return Task.CompletedTask; });
        AddButton(logBar, "Save…", SaveLogsAsync);
        logBar.Controls.Add(autoScroll);
    }

    private void BuildSettingsTab()
    {
        foreach (var box in new[] { connectOnOpen, minimizeToTray, rememberWindow, autoScroll }) box.CheckedChanged += (_, _) => SaveDesktopPreferences();
        autoStart.CheckedChanged += (_, _) => SaveAutoStart();
        AddButton(settingsBar, "Reset settings…", ResetPreferencesAsync);
        AddButton(settingsBar, "Remove all profiles…", ClearProfilesAsync);
        AddScrollablePage(settingsTab, [
            Heading("Starting"), autoStart, connectOnOpen,
            Heading("Window"), minimizeToTray, rememberWindow,
            Paragraph("Closing the window while connected keeps the connection running in the notification area. Use the icon there, or disconnect first, to exit. Exiting always restores your previous Windows proxy settings."),
            Heading("What the app sends"),
            Paragraph("Connecting tests the server with one HTTPS request to the address saved on the Diagnostics tab (https://www.gstatic.com/generate_204 unless you change it) and repeats it every 20 seconds while connected. Finding the fastest server sends one through every profile. Subscriptions are downloaded only when you add or update them. Nothing else is sent."),
            Heading("Shortcuts"),
            Paragraph("F6 connect or disconnect · Ctrl+V paste link · Ctrl+O import file · Ctrl+E edit · Ctrl+L logs · Ctrl+D diagnostics · Ctrl+, settings · Ctrl+F find in logs"),
            Heading("Clean up"), settingsBar]);
    }
    private Label Heading(string text) => new() { Text = text, AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 12, 3, 3) };
    private static Label Paragraph(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(3, 3, 3, 3) };

    private static void AddScrollablePage(TabPage tab, Control[] controls)
    {
        var viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(8) };
        var table = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, RowCount = controls.Length };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < controls.Length; i++)
        {
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.Controls.Add(controls[i], 0, i);
        }
        viewport.Controls.Add(table); tab.Controls.Add(viewport);
        void FitLabels()
        {
            var width = Math.Max(120, viewport.ClientSize.Width - viewport.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - 12);
            foreach (var label in controls.OfType<Label>()) label.MaximumSize = new Size(width, 0);
        }
        viewport.SizeChanged += (_, _) => FitLabels();
        FitLabels();
    }

    private static FlowLayoutPanel Bar() => new() { AutoSize = true, Dock = DockStyle.Top, WrapContents = true, Margin = new Padding(0, 2, 0, 2) };
    private void AddButton(FlowLayoutPanel bar, string text, Func<CancellationToken, Task> command)
    {
        var button = new Button { Text = text, AutoSize = true };
        button.Click += async (_, _) => await RunAsync(command);
        bar.Controls.Add(button);
    }

    private static string? DroppedConfig(IDataObject? data)
    {
        if (data?.GetData(DataFormats.FileDrop) is not string[] files) return null;
        return files.FirstOrDefault(path => File.Exists(path) &&
            (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".jsonc", StringComparison.OrdinalIgnoreCase)));
    }
    private void AcceptDroppedFiles(Control control)
    {
        if (control is not (TextBoxBase or ComboBox or NumericUpDown))
        {
            control.AllowDrop = true;
            control.DragEnter += (_, e) => { if (DroppedConfig(e.Data) is not null) e.Effect = DragDropEffects.Copy; };
            control.DragDrop += async (_, e) => { if (DroppedConfig(e.Data) is { } path) await RunAsync(token => ImportFileAsync(path, token)); };
        }
        foreach (Control child in control.Controls) AcceptDroppedFiles(child);
    }

    private static Control? FocusedControl(Control parent)
    {
        if (parent.Focused) return parent;
        foreach (Control child in parent.Controls)
            if (FocusedControl(child) is { } found) return found;
        return null;
    }

    private async void OnShortcut(object? sender, KeyEventArgs e)
    {
        // Ctrl+V belongs to a field that can be typed in.
        if (e.KeyData == (Keys.Control | Keys.V) && FocusedControl(this) is NumericUpDown or TextBoxBase { ReadOnly: false }) return;
        Func<Task>? action = e.KeyData switch
        {
            Keys.F6 => ConnectOrCancelAsync,
            Keys.Control | Keys.V => () => RunAsync(PasteAsync),
            Keys.Control | Keys.O => () => RunAsync(ImportAsync),
            Keys.Control | Keys.E => () => RunAsync(EditAsync),
            Keys.Control | Keys.F => () => { tabs.SelectedTab = logTab; FindLog(); return Task.CompletedTask; },
            Keys.Control | Keys.L => () => Show(logTab),
            Keys.Control | Keys.D => () => Show(diagnosticTab),
            Keys.Control | Keys.Oemcomma => () => Show(settingsTab),
            _ => null
        };
        if (action is null) return;
        // Before the first await: afterwards the key has already been delivered.
        e.Handled = true; e.SuppressKeyPress = true;
        await action();

        Task Show(TabPage tab) { tabs.SelectedTab = tab; return Task.CompletedTask; }
    }
}
