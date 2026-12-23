using XrayDesktop.App;
using XrayDesktop.Config;
using XrayDesktop.Diagnostics;
using XrayDesktop.Windows;

namespace XrayDesktop.UI;

// Connecting, recovering, the Windows proxy, and diagnostics.
internal sealed partial class MainForm
{
    private static readonly TimeSpan SignInRetryDelay = TimeSpan.FromSeconds(15), StableAfter = TimeSpan.FromMinutes(1);
    private const int SignInAttempts = 4;
    private Profile? connected;
    private bool diagnosing;

    private Task ConnectOrCancelAsync()
    {
        if (!busy) return RunAsync(ToggleConnectionAsync);
        if (connection.State == ConnectionState.Connecting) operation?.Cancel();
        return Task.CompletedTask;
    }
    private async Task ToggleConnectionAsync(CancellationToken token)
    {
        if (connection.Active || session.HasChild) await TryDisconnectAsync();
        else await ConnectAsync(RequireProfile(), token);
    }
    private async Task SwitchAsync(CancellationToken token)
    {
        var profile = RequireProfile();
        if (await TryDisconnectAsync()) await ConnectAsync(profile, token);
    }

    // Right after signing in, the network is often not ready yet.
    private async Task ConnectOnOpenAsync(CancellationToken token)
    {
        var profile = RequireProfile();
        for (var attempt = 1; !await ConnectAsync(profile, token) && lastError is not null && startInBackground && attempt < SignInAttempts; attempt++)
        {
            ShowActivity("Not connected yet. Trying again in a moment…");
            await Task.Delay(SignInRetryDelay, token);
            lastError = null;
        }
    }

    // resuming: the user already agreed to this profile and to replacing the proxy.
    private async Task<bool> ConnectAsync(Profile profile, CancellationToken token, bool resuming = false)
    {
        activity = null;
        await CheckCoreAsync(token);
        if (!resuming && session.Version is { IsBaseline: false } version && !Ask($"This Xray is version {version.Version}, but the app was tested with {Bootstrap.TargetCoreVersion}. Connect anyway?", "Different Xray version")) return false;
        var bytes = await Task.Run(() => ProfileStore.ReadConfig(profile.Path), token);
        var success = await connection.ConnectAsync(profile.Name, bytes, profile.ExistingWorkingDirectory(AppContext.BaseDirectory), new Uri(probe.Https),
            plan => resuming || ConfirmWarnings(plan), original => resuming || ConfirmExternalProxy(), token);
        lastHealth = Environment.TickCount64;
        if (!success) { lastError = connection.Problem; return false; }
        connected = profile;
        Notify("Connected", $"Windows apps now use '{profile.Name}'.", ToolTipIcon.Info);
        return true;
    }
    private bool ConfirmWarnings(RunPlan plan) =>
        MessageBox.Show(this, "This profile has settings the app cannot fully check, for example a local port that other devices on your network might reach:\n\n• " + string.Join("\n• ", plan.Warnings.Take(6)) + "\n\nOnly continue if you trust where this profile came from. Connect anyway?",
            "Check this profile", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    private bool ConfirmExternalProxy() =>
        MessageBox.Show(this, "Windows is already using a proxy or an automatic proxy script, perhaps from your workplace or another app.\n\nXray Desktop will replace it while connected and put it back exactly as it was when you disconnect.\n\nContinue?",
            "Replace existing proxy?", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

    // True when disconnected. False means the user chose to stay connected because
    // Windows could not be put back.
    private async Task<bool> TryDisconnectAsync()
    {
        if (await connection.DisconnectAsync(ignoreProxyFailure: false)) { lastError = connection.Problem; return true; }
        var choice = MessageBox.Show(this, "Your previous Windows proxy settings could not be restored automatically.\n\nNo: stay connected. Nothing changes, and you can review the settings and try again.\nYes: disconnect anyway. Windows may still point at the stopped connection until you restore the settings in Windows Settings > Network & internet > Proxy or reopen this app.\n\nDisconnect anyway?",
            "Could not restore proxy", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (choice != DialogResult.Yes) { lastError = connection.Problem; return false; }
        await connection.DisconnectAsync(ignoreProxyFailure: true);
        lastError = "Windows may still be set to use the stopped connection. Use the notice on this window, reopen this app, or change the proxy in Windows Settings.";
        return true;
    }

    // Xray ended by itself. A connection that had been working is worth one new
    // try; one that ends right away would only fail again.
    private async Task HandleChildExitAsync(CancellationToken token)
    {
        var worked = connection.Since is { } since && DateTimeOffset.Now - since >= StableAfter;
        var restored = await connection.HandleCoreExitAsync();
        var problem = connection.Problem;
        if (worked && restored && settings.Profiles.FirstOrDefault(p => p.Id == connected?.Id) is { } profile)
        {
            session.Log.Add("app", "Xray ended unexpectedly; connecting again.");
            if (await ConnectAsync(profile, token, resuming: true)) return;
        }
        lastError = problem;
        Notify("Connection stopped", restored ? "Xray ended unexpectedly. Your previous Windows proxy settings are back." : "Xray ended unexpectedly, and your Windows proxy settings need attention.", ToolTipIcon.Warning);
    }

    // ---- Windows proxy recovery --------------------------------------------------------

    private async Task RestoreProxyAsync()
    {
        try { await Task.Run(proxy.Restore); session.Log.Add("proxy", "Previous Windows proxy settings restored."); }
        catch (Exception ex) { session.Log.Add("proxy", $"Not restored: {ex.Message}"); await ReviewProxyAsync(); }
    }
    private async Task ReviewProxyAsync()
    {
        var reviewed = await Task.Run(proxy.Inspect);
        switch (ProxyReviewDialog.Ask(this, reviewed))
        {
            case ProxyDecision.RestoreOriginal:
                await Task.Run(() => proxy.ResolveReviewed(reviewed, keepCurrent: false));
                session.Log.Add("proxy", "Saved proxy settings restored and verified.");
                break;
            case ProxyDecision.KeepCurrent:
                await Task.Run(() => proxy.ResolveReviewed(reviewed, keepCurrent: true));
                session.Log.Add("proxy", "The current Windows proxy settings were kept.");
                break;
            case ProxyDecision.ForgetRecord:
                await Task.Run(proxy.SetAsideUnreadableRecord);
                session.Log.Add("proxy", "The unreadable proxy record was set aside.");
                break;
        }
    }

    // ---- Diagnostics ---------------------------------------------------------------------

    private async Task SaveProbePreferencesAsync(CancellationToken token)
    {
        var value = diagnostics.ReadPreferences();
        if (!Ask((probeUnreadable ? "The existing diagnostic preferences are unreadable and will be replaced.\n\n" : "") +
            "Save these addresses and the timeout? The HTTPS address is also used to test every connection. Addresses can contain private parameters and are stored as plain text. Your choices about direct tests are not saved.", "Diagnostic preferences")) return;
        await Task.Run(() => probeStore.Save(value), token);
        probe = value; probeUnreadable = false;
        session.Log.Add("app", "Diagnostic addresses and timeout saved.");
    }
    private async Task RunDiagnosticsAsync(DiagnosticScope scope, CancellationToken token)
    {
        var options = diagnostics.ReadOptions(scope);
        var profile = Selected;
        diagnosing = true; diagnostics.BeginRun();
        IReadOnlyList<DiagnosticResult>? rows = null;
        try
        {
            var context = await Task.Run(() => session.CaptureDiagnostics(profile, proxy.Inspect), token);
            var progress = new Progress<DiagnosticResult>(diagnostics.AddResult);
            rows = await Task.Run(() => diagnosticRunner.RunAsync(context, options, scope, progress, token), token);
        }
        finally { diagnostics.EndRun(rows); diagnosing = false; }
    }
}
