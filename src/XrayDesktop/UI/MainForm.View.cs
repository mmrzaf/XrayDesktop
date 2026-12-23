using System.Runtime.InteropServices;
using System.Text;
using XrayDesktop.App;
using XrayDesktop.Storage;
using XrayDesktop.Windows;

namespace XrayDesktop.UI;

// Shows the current state. Called after every change and on every timer tick, so
// nothing else needs to update a control.
internal sealed partial class MainForm
{
    private static readonly Color Blue = Color.FromArgb(0, 95, 184), Red = Color.FromArgb(176, 52, 52), Gray = Color.FromArgb(96, 96, 96);
    private static readonly Color Green = Color.FromArgb(24, 140, 68), Amber = Color.FromArgb(214, 140, 0), Silver = Color.FromArgb(150, 150, 150);
    private long logId;
    private int displayedLines;

    private void ShowError(Exception ex)
    {
        lastError = ErrorText.Describe(ex);
        session.Log.Add("error", ex.ToString());
        Notify("Xray Desktop needs attention", lastError, ToolTipIcon.Error);
    }
    private void ShowActivity(string text) { activity = text; Render(); }

    private void Render()
    {
        var state = connection.State;
        var idle = !busy && !closing;
        var running = connection.Active || session.HasChild;
        var editable = idle && !running;
        var view = StatusView.Create(state, proxy.Status.State, connection.ProfileName, DateTimeOffset.Now - connection.Since, Selected is not null);

        statusTitle.Text = view.Title;
        statusDetail.Text = activity ?? view.Detail;
        statusDot.ForeColor = view.Tone switch { StatusTone.Good => Green, StatusTone.Working or StatusTone.Problem => Amber, _ => Silver };
        connectButton.Text = view.Button; connectButton.ForeColor = Color.White;
        connectButton.BackColor = state switch
        {
            ConnectionState.Connecting or ConnectionState.Disconnecting => Gray,
            _ => connection.Active ? Red : Blue
        };
        connectButton.Enabled = !closing && (state == ConnectionState.Connecting ? busy : idle && (running || Selected is not null));

        // Choosing is allowed while connected; the switch button applies the choice.
        profiles.Enabled = !closing && (idle || selecting);
        addButton.Enabled = editable;
        moreButton.Enabled = idle;
        fastestItem.Enabled = editable && settings.Profiles.Count > 0;
        updateItem.Enabled = idle && Subscriptions.Count > 0;
        editItem.Enabled = renameItem.Enabled = removeItem.Enabled = editable && Selected is not null;
        removeSubscriptionItem.Enabled = editable && Selected?.SubscriptionId is not null;
        reviewItem.Enabled = idle;
        switchButton.Visible = connection.Active && Selected is not null && Selected.Id != connected?.Id;
        switchButton.Enabled = idle;
        switchButton.Text = $"Switch to “{Selected?.Name}”";
        profileHint.Text = Hint();

        errorText.Text = lastError ?? ""; errorPanel.Visible = lastError is not null;
        recoveryText.Text = view.Notice ?? ""; recoveryPanel.Visible = !busy && view.Notice is not null;
        restoreButton.Visible = proxy.Status.State == ProxyState.RecoveryRequired && !connection.Active;
        cancel.Visible = busy && !closing && state != ConnectionState.Connecting && state != ConnectionState.Disconnecting;

        diagnostics.SetBusy(!idle);
        logBar.Enabled = settingsBar.Enabled = idle;
        autoStart.Enabled = connectOnOpen.Enabled = minimizeToTray.Enabled = rememberWindow.Enabled = idle;
        RenderTray(view, idle && (running || Selected is not null), running);
        PumpLogs();
    }

    private string Hint()
    {
        if (settings.Profiles.Count == 0)
            return "Copy a vless://, vmess://, trojan:// or ss:// link, or your provider's https:// subscription address, and choose Add > Paste link from clipboard. You can also drop a .json file here.";
        if (connection.Active) return connection.Plan is { } plan ? StatusView.Listeners(plan) : "";
        if (Selected is not { } profile) return "";
        if (results.TryGetValue(profile.Id, out var result) && result.Problem is { } problem) return $"Last test: {problem}";
        return Subscriptions.FirstOrDefault(s => s.Id == profile.SubscriptionId) is { } subscription
            ? $"From the subscription {subscription.Name}. Updating it replaces your edits to this profile." : "";
    }

    private void RenderTray(StatusView view, bool canToggle, bool running)
    {
        trayToggle.Text = running ? "Disconnect" : "Connect";
        trayToggle.Enabled = canToggle;
        trayExit.Enabled = !closing;
        var icon = view.Tone switch { StatusTone.Good => StatusIcons.On, StatusTone.Idle => StatusIcons.Off, _ => StatusIcons.Busy };
        if (!ReferenceEquals(tray.Icon, icon)) tray.Icon = icon;
        var tooltip = $"{Bootstrap.ProductName}: {view.Title}";
        if (tray.Text != tooltip) tray.Text = tooltip;
    }

    // ---- Logs ------------------------------------------------------------------------------

    private void PumpLogs()
    {
        var batch = session.Log.ReadAfter(logId); logId = batch.Id;
        if (batch.Lines.Length == 0) return;
        var selection = logs.SelectionStart; var selectionLength = logs.SelectionLength;
        if (displayedLines + batch.Lines.Length > LogBuffer.MaxLines || logs.TextLength + batch.Lines.Sum(l => l.Length + 2) > LogBuffer.MaxChars)
        {
            var retained = session.Log.ReadAfter(0);
            logs.Text = string.Join(Environment.NewLine, retained.Lines) + Environment.NewLine;
            displayedLines = retained.Lines.Length; logId = retained.Id;
        }
        else { logs.AppendText(string.Join(Environment.NewLine, batch.Lines) + Environment.NewLine); displayedLines += batch.Lines.Length; }
        if (autoScroll.Checked) { logs.SelectionStart = logs.TextLength; logs.ScrollToCaret(); }
        else { logs.Select(Math.Min(selection, logs.TextLength), Math.Min(selectionLength, Math.Max(0, logs.TextLength - selection))); logs.ScrollToCaret(); }
    }

    private void FindLog()
    {
        if (TextPrompt.Ask(this, "Find in logs", "Text to find:", logs.SelectedText) is not { } text) return;
        var start = Math.Min(logs.TextLength, logs.SelectionStart + logs.SelectionLength);
        var index = logs.Text.IndexOf(text, start, StringComparison.OrdinalIgnoreCase);
        if (index < 0) index = logs.Text.IndexOf(text, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            MessageBox.Show(this, "Not found. Only the most recent log lines are kept.", "Find in logs", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        logs.Select(index, text.Length); logs.ScrollToCaret(); logs.Focus();
    }
    private bool ConfirmRawLogs() => logs.TextLength > 0 &&
        MessageBox.Show(this, "Logs can contain server addresses, the sites you opened and private folder names. Only share them with someone you trust.\n\nContinue?", "Private data", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    private void CopyLogs()
    {
        if (!ConfirmRawLogs()) return;
        try { Clipboard.SetText(logs.Text); }
        catch (ExternalException ex) { throw new InvalidOperationException("Another program is using the clipboard. Try again.", ex); }
    }
    private async Task SaveLogsAsync(CancellationToken token)
    {
        if (!ConfirmRawLogs()) return;
        using var dialog = new SaveFileDialog { Filter = "Text logs (*.log)|*.log|Text files (*.txt)|*.txt", FileName = "xray-session.log", OverwritePrompt = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var bytes = Encoding.UTF8.GetBytes(string.Join(Environment.NewLine, session.Log.ReadAfter(0).Lines) + Environment.NewLine);
        var path = dialog.FileName;
        await Task.Run(() => AtomicFile.Write(path, bytes), token);
    }
}
