using System.ComponentModel;
using System.Diagnostics;
using XrayDesktop.Config;
using XrayDesktop.Windows;

namespace XrayDesktop.App;

internal enum ConnectionState { Disconnected, Connecting, Connected, Unstable, Disconnecting }

// What the user sees as one switch: start the core, prove the tunnel works,
// then point Windows at it. Disconnect reverses the order so Windows never
// keeps a proxy that nothing serves. Called serially by the UI command gate.
internal sealed class ConnectionController(SessionController session, ProxyController proxy)
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(15), HealthTimeout = TimeSpan.FromSeconds(8);
    private const int UnstableAfterFailures = 2;
    private int failures;
    private volatile bool shuttingDown;
    private Process? guard;

    internal ConnectionState State { get; private set; } = ConnectionState.Disconnected;
    internal string? ProfileName { get; private set; }
    internal string? Problem { get; private set; }
    internal RunPlan? Plan { get; private set; }
    internal DateTimeOffset? Since { get; private set; }
    internal bool Active => State is ConnectionState.Connected or ConnectionState.Unstable;

    // Returns false when the user declined a confirmation or the attempt failed
    // (Problem explains why). Everything started is undone before returning.
    internal async Task<bool> ConnectAsync(string name, byte[] config, string workingDirectory, Uri probe,
        Func<RunPlan, bool> confirmWarnings, Func<ProxySettings, bool> confirmExternalProxy, CancellationToken token)
    {
        State = ConnectionState.Connecting; Problem = null; ProfileName = name; Plan = null; shuttingDown = false;
        try
        {
            try { await RestoreProxyAsync().ConfigureAwait(true); }
            catch (Exception ex)
            { throw new InvalidOperationException("Your Windows proxy settings need attention before you can connect. Use the notice on this window to restore or review them.", ex); }
            if (session.Version is null) await Task.Run(() => session.CheckAsync(token), token).ConfigureAwait(true);
            var plan = await Task.Run(() => RunPlan.Prepare(config), token).ConfigureAwait(true);
            foreach (var line in plan.Adjustments) session.Log.Add("app", line);
            if (plan.Warnings.Count > 0 && !confirmWarnings(plan)) { State = ConnectionState.Disconnected; return false; }
            await Task.Run(() => session.StartAsync(plan.Config, workingDirectory, plan.Http, token), token).ConfigureAwait(true);
            await Task.Run(() => HttpProxyProbe.VerifyAsync(plan.Http, probe, ProbeTimeout, token), token).ConfigureAwait(true);
            var original = await Task.Run(proxy.PrepareAcquire, token).ConfigureAwait(true);
            if (original.External && !confirmExternalProxy(original))
            {
                await UndoAsync().ConfigureAwait(true);
                State = ConnectionState.Disconnected;
                return false;
            }
            token.ThrowIfCancellationRequested();
            // The transaction itself is never interrupted by cancellation.
            await Task.Run(() => proxy.Acquire(original, plan.Http, VerifyStillWanted), CancellationToken.None).ConfigureAwait(true);
            if (proxy.Status.Journal is { } journal) guard = ProxyGuard.Launch(journal.Id);
            if (guard is null) session.Log.Add("proxy", "Crash guard could not start; after a crash the proxy is restored the next time the app opens.");
            failures = 0; Plan = plan; Since = DateTimeOffset.Now; State = ConnectionState.Connected;
            session.Log.Add("app", $"Connected through '{name}'.");
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            await UndoAsync().ConfigureAwait(true);
            State = ConnectionState.Disconnected;
            throw;
        }
        catch (Exception ex)
        {
            // When Xray died, whatever failed because of that is not the cause.
            var died = session.ChildExited;
            session.Log.Add("error", ex.ToString());
            await UndoAsync().ConfigureAwait(true);
            Problem = died ? "Xray stopped while connecting." + session.CoreReason : ErrorText.Describe(ex);
            State = ConnectionState.Disconnected;
            return false;
        }
    }

    // False means the Windows proxy could not be restored; the core is left
    // running so the proxy still works. The caller decides what to offer.
    internal async Task<bool> DisconnectAsync(bool ignoreProxyFailure)
    {
        var previous = State;
        State = ConnectionState.Disconnecting; Problem = null;
        try { await RestoreProxyAsync().ConfigureAwait(true); }
        catch (Exception ex)
        {
            session.Log.Add("proxy", $"Restoration not verified: {ex.Message}");
            if (!ignoreProxyFailure)
            {
                State = previous;
                Problem = "Your previous Windows proxy settings could not be restored, so the connection was kept running. " + ErrorText.Describe(ex);
                return false;
            }
        }
        try { if (session.HasChild) await Task.Run(session.StopAsync).ConfigureAwait(true); }
        catch (Exception ex)
        {
            session.Log.Add("error", ex.ToString());
            Problem = "Disconnected, but Xray did not stop cleanly. " + ErrorText.Describe(ex);
        }
        State = ConnectionState.Disconnected; Since = null; Plan = null;
        return true;
    }

    // Xray ended without being asked to. Windows must stop pointing at it first.
    // Returns whether the previous Windows settings are back.
    internal async Task<bool> HandleCoreExitAsync()
    {
        var restored = true;
        try { await RestoreProxyAsync().ConfigureAwait(true); }
        catch (Exception ex) { restored = false; session.Log.Add("proxy", $"Xray exited; proxy not restored: {ex.Message}"); }
        try { await Task.Run(session.PollAsync).ConfigureAwait(true); }
        catch (Exception ex) { session.Log.Add("error", ex.ToString()); }
        State = ConnectionState.Disconnected; Since = null; Plan = null;
        Problem = $"The connection stopped because Xray ended unexpectedly (code {session.LastExitCode?.ToString() ?? "unknown"}). " +
            (restored ? "Your previous Windows proxy settings are back." : "Your previous Windows proxy settings are not back yet; restore them with the notice on this window.") + session.CoreReason;
        return restored;
    }

    // One cheap request through the tunnel. Two misses in a row means unstable.
    internal async Task CheckHealthAsync(Uri probe, CancellationToken token)
    {
        if (!Active || session.ActiveEndpoint is not { } endpoint) return;
        try
        {
            await Task.Run(() => HttpProxyProbe.VerifyAsync(endpoint, probe, HealthTimeout, token), token).ConfigureAwait(true);
            if (!Active) return; // Disconnected while the probe was in flight.
            if (State == ConnectionState.Unstable) session.Log.Add("app", "Connection recovered.");
            failures = 0; State = ConnectionState.Connected;
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            failures++;
            if (failures >= UnstableAfterFailures && State == ConnectionState.Connected)
            { State = ConnectionState.Unstable; session.Log.Add("app", "The server stopped answering."); }
        }
    }

    // Synchronous best effort for Windows shutdown/logoff, where there is no
    // time for the async path. A connect still in progress cannot finish after it.
    internal void ShutdownNow()
    {
        shuttingDown = true;
        try { proxy.Restore(); EndGuard(); }
        catch (Exception) { session.Log.Add("proxy", "Shutdown restore not verified; recovery continues at next launch."); }
        try { Task.Run(session.StopAsync).Wait(TimeSpan.FromSeconds(3)); } catch (Exception) { /* The job object ends Xray with this process. */ }
        State = ConnectionState.Disconnected; Since = null; Plan = null;
    }

    private void VerifyStillWanted()
    {
        if (shuttingDown) throw new InvalidOperationException("Windows is shutting down.");
        session.VerifyHttpOwner();
    }

    private async Task RestoreProxyAsync()
    {
        await Task.Run(proxy.Restore).ConfigureAwait(true);
        EndGuard();
    }

    // With the proxy restored there is nothing left to guard.
    private void EndGuard()
    {
        if (guard is not { } process) return;
        guard = null;
        try { process.Kill(); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { /* It ended by itself. */ }
        finally { process.Dispose(); }
    }

    private async Task UndoAsync()
    {
        try { await RestoreProxyAsync().ConfigureAwait(true); }
        catch (Exception ex) { session.Log.Add("proxy", $"Cleanup after a failed connect could not verify the Windows proxy: {ex.Message}"); }
        try
        {
            if (session.ChildExited) await Task.Run(session.PollAsync).ConfigureAwait(true);
            else if (session.HasChild) await Task.Run(session.StopAsync).ConfigureAwait(true);
        }
        catch (Exception ex) { session.Log.Add("error", ex.ToString()); }
    }
}
