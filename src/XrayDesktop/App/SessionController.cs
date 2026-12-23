using System.ComponentModel;
using System.Diagnostics;
using XrayDesktop.Config;
using XrayDesktop.Core;
using XrayDesktop.Diagnostics;
using XrayDesktop.Storage;
using XrayDesktop.Windows;

namespace XrayDesktop.App;

internal enum CoreState { Missing, Checking, Stopped, Validating, Starting, Running, Stopping, Faulted }

// All commands are called serially by the UI command gate; poll never overlaps a command.
internal sealed class SessionController(string baseDirectory, string dataDirectory)
{
    private static readonly TimeSpan ListenerTimeout = TimeSpan.FromSeconds(10);
    private readonly XrayProcess core = new(baseDirectory);
    private OwnedProcess? child;
    private RunSnapshot? snapshot;
    private long outputStart;
    internal LogBuffer Log { get; } = new();
    internal CoreState State { get; private set; } = CoreState.Stopped;
    internal CoreCheck? Version { get; private set; }
    internal int? Pid => child?.Id;
    internal bool HasChild => child is not null;
    internal bool ChildExited => child?.HasExited == true;
    internal DateTimeOffset? Started { get; private set; }
    internal int? LastExitCode { get; private set; }
    internal Inbound? ActiveEndpoint { get; private set; }

    // What this run of Xray said before it ended, ready to follow a sentence.
    // Complete only after the process was released, which drains its output.
    internal string CoreReason => Quote(Log.ReadAfter(outputStart, "stdout", "stderr").Lines);
    private static string Quote(IEnumerable<string> output) => CoreOutput.Cause(output) is { } cause ? $" Xray says: {cause}" : "";

    internal void VerifyHttpOwner()
    {
        if (child is null || child.HasExited || ActiveEndpoint is not { Protocol: "http", Authenticated: false } endpoint ||
            !TcpListeners.IsOwned(endpoint, child.Id) || child.HasExited)
            throw new InvalidOperationException("Xray's local port is no longer open. Try connecting again.");
    }

    internal DiagnosticContext CaptureDiagnostics(Profile? profile, Func<ProxyStatus> readProxy)
    {
        var active = snapshot;
        byte[]? bytes = null;
        var readFailed = false;
        try
        {
            if (active is not null) { active.Verify(); bytes = ProfileStore.ReadConfig(active.Path); active.Verify(); }
            else if (profile is not null) bytes = ProfileStore.ReadConfig(profile.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { readFailed = true; bytes = null; Log.Add("diagnostics", "Configuration unavailable; other diagnostics may still run."); }
        var endpoints = bytes is null ? Array.Empty<Inbound>() : ConfigInspector.Inspect(bytes).Endpoints;
        var owned = child;
        return new(bytes, active?.WorkingDirectory ?? profile?.ExistingWorkingDirectory(core.Folder), ActiveEndpoint,
            endpoints, owned?.Id, endpoint => owned is not null && !owned.HasExited && TcpListeners.IsOwned(endpoint, owned.Id) && !owned.HasExited,
            () => owned is not null && !owned.HasExited, readProxy, active, LastExitCode, readFailed, Started, line => Log.Add("diagnostic-validation", line));
    }

    internal async Task CheckAsync(CancellationToken token)
    {
        if (HasChild) throw new InvalidOperationException("Disconnect before checking xray.exe.");
        State = CoreState.Checking; Version = null;
        try
        {
            Version = await core.CheckAsync(token).ConfigureAwait(false);
            Log.Add("app", $"Detected Xray {Version.Version}{(Version.IsBaseline ? "" : " (outside tested baseline)")}");
            var processes = Process.GetProcessesByName("xray");
            try { if (processes.Length > 0) Log.Add("app", $"Found {processes.Length} existing Xray process(es); they will not be stopped."); }
            finally { foreach (var process in processes) process.Dispose(); }
            State = CoreState.Stopped;
        }
        catch { State = core.Exists ? CoreState.Faulted : CoreState.Missing; throw; }
    }

    internal async Task<CommandResult> ValidateAsync(byte[] bytes, string workingDirectory, CancellationToken token)
    {
        if (HasChild) throw new InvalidOperationException("Disconnect before checking another configuration.");
        State = CoreState.Validating;
        try
        {
            using var candidate = new RunSnapshot(dataDirectory, bytes, workingDirectory);
            var result = await ValidateSnapshotAsync(candidate, token).ConfigureAwait(false);
            State = result.ExitCode == 0 ? CoreState.Stopped : CoreState.Faulted;
            return result;
        }
        catch { State = CoreState.Faulted; throw; }
    }

    // The sentence for a configuration Xray refused.
    internal static string Rejection(string subject, CommandResult result) => $"{subject} is not a valid Xray configuration.{Quote(result.Output)}";

    private async Task<CommandResult> ValidateSnapshotAsync(RunSnapshot candidate, CancellationToken token)
    {
        var result = await core.ValidateAsync(candidate, token).ConfigureAwait(false);
        foreach (var line in result.Output) Log.Add("validation", line);
        Log.Add("app", $"Validation exit {result.ExitCode}, {result.Elapsed.TotalMilliseconds:0} ms.");
        return result;
    }

    // Returns once Xray itself holds the given listener.
    internal async Task StartAsync(byte[] bytes, string workingDirectory, Inbound endpoint, CancellationToken token)
    {
        if (HasChild) throw new InvalidOperationException("Xray is already running.");
        LastExitCode = null; State = CoreState.Validating;
        try
        {
            snapshot = new RunSnapshot(dataDirectory, bytes, workingDirectory);
            var result = await ValidateSnapshotAsync(snapshot, token).ConfigureAwait(false);
            if (result.ExitCode != 0) throw new InvalidDataException(Rejection("This profile", result));
            token.ThrowIfCancellationRequested();
            State = CoreState.Starting;
            outputStart = Log.ReadAfter(0).Id;
            child = core.Start(snapshot, Log);
            Started = DateTimeOffset.Now;
            await WaitForListenerAsync(child, endpoint, token).ConfigureAwait(false);
            ActiveEndpoint = endpoint;
            State = CoreState.Running;
            Log.Add("app", $"Xray process {child.Id} listens on {endpoint.HostPort}. The connection is not tested yet.");
        }
        catch
        {
            try { await ReleaseAsync().ConfigureAwait(false); }
            finally { State = CoreState.Faulted; }
            throw;
        }
    }

    private async Task WaitForListenerAsync(OwnedProcess started, Inbound endpoint, CancellationToken token)
    {
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            await Task.Delay(200, token).ConfigureAwait(false);
            if (started.HasExited)
            {
                LastExitCode = started.ExitCode;
                await ReleaseAsync().ConfigureAwait(false);
                throw new InvalidOperationException($"Xray stopped right after starting (code {LastExitCode}).{CoreReason}");
            }
            try { if (TcpListeners.IsOwned(endpoint, started.Id)) return; }
            // The table can change while it is read; the next round reads it again.
            catch (Exception ex) when (ex is Win32Exception or InvalidDataException or InvalidOperationException) { }
            if (elapsed.Elapsed >= ListenerTimeout)
                throw new TimeoutException($"Xray started but did not open its local port {endpoint.Port} within {ListenerTimeout.TotalSeconds:0} seconds. Try connecting again.");
        }
    }

    internal async Task StopAsync()
    {
        State = CoreState.Stopping;
        try { await ReleaseAsync().ConfigureAwait(false); State = CoreState.Stopped; Log.Add("app", "Xray stopped."); }
        catch { State = CoreState.Faulted; throw; }
    }

    internal async Task PollAsync()
    {
        if (child is null || !child.HasExited) return;
        LastExitCode = child.ExitCode;
        Log.Add("app", $"Xray exited unexpectedly (code {LastExitCode}).");
        try { await ReleaseAsync().ConfigureAwait(false); }
        finally { State = CoreState.Faulted; }
    }

    private async Task ReleaseAsync()
    {
        ActiveEndpoint = null; Started = null;
        var owned = child; var used = snapshot;
        child = null; snapshot = null;
        // If the process cannot be ended cleanly, its snapshot stays until the next
        // start of the app rather than disappearing under a running core.
        if (owned is not null) await owned.DisposeAsync().ConfigureAwait(false);
        used?.Dispose();
    }
}
