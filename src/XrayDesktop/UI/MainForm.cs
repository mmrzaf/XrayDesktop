using System.Text.Json;
using XrayDesktop.App;
using XrayDesktop.Config;
using XrayDesktop.Diagnostics;
using XrayDesktop.Storage;
using XrayDesktop.Windows;

namespace XrayDesktop.UI;

// State, the command gate and the background polls. The other parts of this
// class hold the layout, profiles, connection, desktop behavior and rendering.
internal sealed partial class MainForm : Form
{
    private static readonly string DataDirectory = Path.Combine(AppContext.BaseDirectory, "data");
    private static readonly TimeSpan HealthInterval = TimeSpan.FromSeconds(20), ProxyInterval = TimeSpan.FromSeconds(3);
    private readonly ProfileStore store = new(DataDirectory);
    private readonly SessionController session = new(AppContext.BaseDirectory, DataDirectory);
    private readonly ProxyController proxy = new(new SystemProxy(), ProxyRecovery.ForCurrentUser());
    private readonly ConnectionController connection;
    private readonly ServerTester tester = new(AppContext.BaseDirectory, DataDirectory);
    private readonly DiagnosticsPanel diagnostics = new();
    private readonly DiagnosticRunner diagnosticRunner = new(AppContext.BaseDirectory, DataDirectory);
    private readonly ProbePreferenceStore probeStore = new(DataDirectory);
    private readonly DesktopPreferenceStore desktopStore = new(DataDirectory);
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 300 };
    private readonly bool startInBackground;

    // Always what is saved on disk; the window never shows an unsaved list.
    private ProfileSettings settings = ProfileSettings.Empty;
    private ProbePreferences probe = ProbePreferences.Defaults;
    private DesktopPreferences desktopPreferences = DesktopPreferences.Defaults;
    private bool settingsUnreadable, probeUnreadable, desktopUnreadable;

    private CancellationTokenSource? operation;
    private bool busy, closing, allowClose, exitRequested, initialized;
    private bool updating; // Controls are being filled by code, not by the user.
    private string? lastError, activity;
    private long lastProxyPoll, lastHealth;
    private Task? proxyPoll, healthPoll;
    private CancellationTokenSource? healthSource;

    internal MainForm(bool startInBackground = false)
    {
        this.startInBackground = startInBackground;
        connection = new ConnectionController(session, proxy);
        BuildLayout();
        ConfigureTray();
        Resize += (_, _) =>
        {
            if (WindowState != FormWindowState.Minimized) lastVisibleState = WindowState;
            else if (initialized && !busy && !closing && desktopPreferences.MinimizeToTray && tray.Visible && Visible) Hide();
        };
        Shown += OnShown;
        timer.Tick += OnTick;
        FormClosing += OnClosing;
        KeyPreview = true;
        KeyDown += OnShortcut;
        if (startInBackground) WindowState = FormWindowState.Minimized;
        Render();
    }

    private async void OnShown(object? sender, EventArgs e)
    {
        tray.Visible = true;
        if (startInBackground) Hide();
        await RunAsync(InitializeAsync);
        initialized = true;
        if (closing || IsDisposed) return;
        timer.Start();
        if (desktopPreferences.ConnectOnOpen && Selected is not null && lastError is null) await RunAsync(ConnectOnOpenAsync);
    }

    // The single command gate: one mutating command at a time, always cancellable,
    // never overlapping the background polls.
    private async Task RunAsync(Func<CancellationToken, Task> command)
    {
        if (busy || closing) return;
        busy = true; using var source = new CancellationTokenSource(); operation = source; lastError = null; Render();
        try
        {
            healthSource?.Cancel(); // A command must not wait behind a slow health probe.
            await WaitForPollsAsync();
            source.Token.ThrowIfCancellationRequested();
            await command(source.Token);
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { session.Log.Add("app", "Operation cancelled."); }
        catch (Exception ex) { ShowError(ex); }
        finally { operation = null; busy = false; activity = null; Render(); if (closing && !IsDisposed) BeginInvoke((Action)Close); }
    }
    private Task RunAsync(Action command) => RunAsync(_ => { command(); return Task.CompletedTask; });

    private async Task WaitForPollsAsync()
    {
        foreach (var pending in new[] { proxyPoll, healthPoll })
        {
            if (pending is null) continue;
            try { await pending; }
            catch (Exception) { /* Pollers record their own failures; commands perform fresh checks. */ }
        }
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        Render();
        // A command that depends on a dead core would only fail slowly.
        if (busy || closing) { if (diagnosing && session.ChildExited) operation?.Cancel(); return; }
        if (proxyPoll is not null || healthPoll is not null) return;
        try
        {
            if (session.ChildExited) { await RunAsync(HandleChildExitAsync); return; }
            var now = Environment.TickCount64;
            if (connection.Active && now - lastHealth >= HealthInterval.TotalMilliseconds) { lastHealth = now; await PollHealthAsync(); }
            else if (now - lastProxyPoll >= ProxyInterval.TotalMilliseconds) { lastProxyPoll = now; await PollProxyAsync(); }
        }
        catch (OperationCanceledException) { /* A command took over the session. */ }
        catch (Exception ex) { session.Log.Add("app", $"Session poll failed: {ex.Message}"); }
    }
    private async Task PollHealthAsync()
    {
        var before = connection.State;
        using var source = new CancellationTokenSource();
        try
        {
            healthSource = source;
            await (healthPoll = connection.CheckHealthAsync(new Uri(probe.Https), source.Token));
        }
        finally { healthPoll = null; healthSource = null; if (!IsDisposed) Render(); }
        if (before == ConnectionState.Connected && connection.State == ConnectionState.Unstable)
            Notify("Connection problem", "The server stopped answering. Open Xray Desktop to choose another profile or disconnect.", ToolTipIcon.Warning);
    }
    // Read-only polling must not disable controls or steal focus while typing.
    private async Task PollProxyAsync()
    {
        try { await (proxyPoll = Task.Run(proxy.Inspect)); }
        finally { proxyPoll = null; if (!IsDisposed) Render(); }
    }

    private async Task InitializeAsync(CancellationToken token)
    {
        // Recovery precedes core detection, including when xray.exe is missing.
        try
        {
            var initial = await Task.Run(proxy.Inspect);
            await Task.Run(proxy.Restore);
            if (initial.Journal is not null) session.Log.Add("proxy", "Interrupted proxy transaction recovered and verified.");
        }
        catch (Exception ex) { session.Log.Add("proxy", $"Startup recovery incomplete: {ex.Message}"); }
        var stale = await Task.Run(() => RunSnapshot.RemoveStale(DataDirectory), token);
        if (stale > 0) session.Log.Add("app", $"Removed {stale} leftover runtime configuration(s) of an earlier run.");

        try { desktopPreferences = await Task.Run(desktopStore.Load, token); }
        catch (Exception ex) when (IsUnreadable(ex)) { desktopUnreadable = true; session.Log.Add("app", $"Window preferences unreadable; defaults used, original kept: {ex.Message}"); }
        try { probe = await Task.Run(probeStore.Load, token); }
        catch (Exception ex) when (IsUnreadable(ex)) { probeUnreadable = true; session.Log.Add("app", $"Diagnostic preferences unreadable; defaults used, original kept: {ex.Message}"); }
        try { await Task.Run(AutoStart.FollowMove, token); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { session.Log.Add("app", $"Start with Windows could not be updated: {ex.Message}"); }
        ApplyPreferences(); diagnostics.ApplyPreferences(probe);
        if (desktopPreferences is { RememberWindow: true, Placement: { } placement }) RestorePlacement(placement);
        else if (WindowState == FormWindowState.Normal) RestorePlacement(CapturePlacement());

        string? problem = null;
        try { settings = await Task.Run(store.Load, token); }
        catch (Exception ex) when (IsUnreadable(ex))
        {
            settingsUnreadable = true;
            problem = $"Your profile list could not be read, so it is not shown. The file was not changed. {ErrorText.Describe(ex)}";
            session.Log.Add("app", $"Profile list unreadable: {ex.Message}");
        }
        RefreshProfiles();
        await InspectAsync(token);
        await CheckCoreAsync(token);
        lastError ??= problem;
    }
    private static bool IsUnreadable(Exception ex) => ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidDataException or NotSupportedException;
    private Task CheckCoreAsync(CancellationToken token) => Task.Run(() => session.CheckAsync(token), token);
}
