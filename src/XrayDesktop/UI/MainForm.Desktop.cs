using System.Security;
using XrayDesktop.App;
using XrayDesktop.Diagnostics;
using XrayDesktop.Windows;

namespace XrayDesktop.UI;

// Notification area, saved preferences, window placement and closing.
internal sealed partial class MainForm
{
    private readonly NotifyIcon tray = new() { Icon = StatusIcons.Off, Text = Bootstrap.ProductName };
    private readonly ContextMenuStrip trayMenu = new();
    private readonly ToolStripMenuItem trayShow = new("Open Xray Desktop"), trayToggle = new("Connect"), trayExit = new("Exit");
    private FormWindowState lastVisibleState = FormWindowState.Normal;
    private bool trayHinted;

    private void ConfigureTray()
    {
        trayMenu.Items.AddRange([trayShow, trayToggle, new ToolStripSeparator(), trayExit]);
        tray.ContextMenuStrip = trayMenu;
        tray.DoubleClick += (_, _) => ShowWindow();
        tray.BalloonTipClicked += (_, _) => ShowWindow();
        trayShow.Click += (_, _) => ShowWindow();
        trayToggle.Click += async (_, _) =>
        {
            if (busy || closing) return;
            ShowWindow(); // Confirmations and errors keep a visible owner.
            await RunAsync(ToggleConnectionAsync);
        };
        trayExit.Click += (_, _) => { if (closing) return; exitRequested = true; ShowWindow(); Close(); };
    }
    internal void ShowWindow()
    {
        if (WindowState == FormWindowState.Minimized) WindowState = lastVisibleState;
        if (!Visible) Show();
        Activate();
    }
    private void Notify(string title, string text, ToolTipIcon icon)
    {
        if (tray.Visible && (!Visible || WindowState == FormWindowState.Minimized)) tray.ShowBalloonTip(5000, title, text, icon);
    }

    private WindowPlacement CapturePlacement()
    {
        var state = WindowState == FormWindowState.Minimized ? lastVisibleState : WindowState;
        var bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        return new(bounds.X, bounds.Y, bounds.Width, bounds.Height, state == FormWindowState.Maximized);
    }
    private void RestorePlacement(WindowPlacement placement)
    {
        var primary = Screen.PrimaryScreen?.WorkingArea ?? Screen.FromControl(this).WorkingArea;
        var bounds = placement.Fit(Screen.AllScreens.Select(screen => screen.WorkingArea).ToArray(), primary, MinimumSize);
        MinimumSize = new Size(Math.Min(MinimumSize.Width, bounds.Width), Math.Min(MinimumSize.Height, bounds.Height));
        StartPosition = FormStartPosition.Manual; Bounds = bounds;
        if (!placement.Maximized) return;
        if (WindowState == FormWindowState.Minimized) lastVisibleState = FormWindowState.Maximized;
        else WindowState = FormWindowState.Maximized;
    }

    // ---- Preferences: saved the moment they change ---------------------------------------

    private void ApplyPreferences()
    {
        updating = true;
        try
        {
            connectOnOpen.Checked = desktopPreferences.ConnectOnOpen;
            minimizeToTray.Checked = desktopPreferences.MinimizeToTray;
            rememberWindow.Checked = desktopPreferences.RememberWindow;
            autoScroll.Checked = desktopPreferences.AutoScrollLogs;
            autoStart.Checked = AutoStart.Enabled;
        }
        finally { updating = false; }
    }
    private void SaveDesktopPreferences()
    {
        if (updating || !initialized) return;
        try
        {
            SaveDesktop(desktopPreferences with
            {
                ConnectOnOpen = connectOnOpen.Checked, MinimizeToTray = minimizeToTray.Checked, AutoScrollLogs = autoScroll.Checked,
                RememberWindow = rememberWindow.Checked, Placement = rememberWindow.Checked ? CapturePlacement() : null
            });
        }
        catch (Exception ex) { ApplyPreferences(); ShowError(ex); Render(); }
    }
    private void SaveDesktop(DesktopPreferences value)
    {
        if (desktopUnreadable) desktopStore.SetAsideUnreadable();
        desktopUnreadable = false;
        desktopStore.Save(value);
        desktopPreferences = value;
    }
    private void SaveAutoStart()
    {
        if (updating || !initialized) return;
        try { AutoStart.Set(autoStart.Checked); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or InvalidOperationException)
        { ApplyPreferences(); ShowError(new InvalidOperationException("Windows did not allow changing the startup setting. " + ex.Message, ex)); Render(); }
    }
    private async Task ResetPreferencesAsync(CancellationToken token)
    {
        if (!Ask("Reset all settings on this tab and the Diagnostics addresses? Profiles are not touched.", "Reset settings")) return;
        SaveDesktop(DesktopPreferences.Defaults);
        await Task.Run(() => AutoStart.Set(false), token);
        await Task.Run(() => probeStore.Save(ProbePreferences.Defaults), token);
        probe = ProbePreferences.Defaults; probeUnreadable = false;
        ApplyPreferences(); diagnostics.ApplyPreferences(probe);
    }

    // ---- Closing ------------------------------------------------------------------------

    private async void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (allowClose) return;
        // Windows is ending the session: no time for the async path, so put the proxy back right now.
        if (e.CloseReason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing)
        {
            closing = true; timer.Stop(); operation?.Cancel(); healthSource?.Cancel(); connection.ShutdownNow();
            return;
        }
        // Closing the window while connected keeps the connection alive in the tray.
        if (e.CloseReason == CloseReason.UserClosing && !exitRequested && connection.Active)
        {
            e.Cancel = true; Hide();
            if (!trayHinted) { trayHinted = true; Notify("Still connected", "Xray Desktop keeps running here. Use this icon to disconnect or exit.", ToolTipIcon.Info); }
            return;
        }
        e.Cancel = true; closing = true; operation?.Cancel(); healthSource?.Cancel(); Render();
        if (!Visible || WindowState == FormWindowState.Minimized) ShowWindow();
        if (busy) return; // The cancelled command closes the window when it is done.
        busy = true; timer.Stop();
        try
        {
            await WaitForPollsAsync();
            if (await TryDisconnectAsync())
            {
                SavePlacement();
                allowClose = true; BeginInvoke((Action)Close);
            }
            else StayOpen();
        }
        catch (Exception ex) { ShowError(ex); StayOpen(); }
        finally { busy = false; if (!allowClose) Render(); }
    }
    private void StayOpen() { closing = false; exitRequested = false; timer.Start(); }
    private void SavePlacement()
    {
        if (!initialized || desktopUnreadable || !desktopPreferences.RememberWindow) return;
        // Not worth keeping the app open for; the next start only opens elsewhere.
        try { SaveDesktop(desktopPreferences with { Placement = CapturePlacement() }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { session.Log.Add("app", $"Window position not saved: {ex.Message}"); }
    }

    // Windows asked every program to end, and then another one refused. This app has
    // already disconnected, so it carries on from there.
    protected override void WndProc(ref Message m)
    {
        const int EndSession = 0x0016;
        base.WndProc(ref m);
        if (m.Msg != EndSession || m.WParam != IntPtr.Zero || !closing || IsDisposed) return;
        StayOpen();
        lastError = "Windows began to shut down, so the connection was ended. Connect again to continue.";
        Render();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Dispose(); tips.Dispose(); addMenu.Dispose(); moreMenu.Dispose();
            tray.Visible = false; tray.Dispose(); trayMenu.Dispose();
        }
        base.Dispose(disposing);
    }
}
