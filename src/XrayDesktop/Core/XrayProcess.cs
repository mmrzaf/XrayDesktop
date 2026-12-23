using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using XrayDesktop.Config;
using XrayDesktop.Storage;

namespace XrayDesktop.Core;

internal sealed record CoreCheck(string Version, bool IsBaseline);
internal sealed record CommandResult(int ExitCode, TimeSpan Elapsed, string[] Output);

internal sealed class XrayProcess(string baseDirectory)
{
    // The app folder, which also holds the geodata.
    internal string Folder { get; } = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory));
    internal string Executable => Path.Combine(Folder, "xray.exe");
    internal bool Exists => File.Exists(Executable);
    internal ProcessStartInfo BuildStartInfo(string workingDirectory, params string[] args)
    {
        var info = new ProcessStartInfo(Executable)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        // Xray reads settings from variables named xray.* or XRAY_*. Leftovers from
        // another client must not change what the user's configuration does.
        foreach (var key in info.Environment.Keys.Where(IsXrayVariable).ToArray()) info.Environment.Remove(key);
        info.Environment["XRAY_LOCATION_ASSET"] = Folder;
        return info;
    }
    private static bool IsXrayVariable(string name) =>
        name.StartsWith("xray.", StringComparison.OrdinalIgnoreCase) || name.StartsWith("XRAY_", StringComparison.OrdinalIgnoreCase);

    internal async Task<CoreCheck> CheckAsync(CancellationToken token)
    {
        if (!Exists) throw new FileNotFoundException("xray.exe is missing next to this app. Extract the whole ZIP again and keep the files together. If it disappears again, check whether your antivirus removed it.");
        var result = await ExecuteAsync(BuildStartInfo(Folder, "version"), TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
        if (result.ExitCode != 0) throw new InvalidOperationException($"xray.exe did not run correctly (exit code {result.ExitCode}). Extract the whole ZIP again.");
        var version = ParseVersion(result.Output);
        return new(version, version == Bootstrap.TargetCoreVersion);
    }

    internal static string ParseVersion(IEnumerable<string> output)
    {
        foreach (var line in output)
        {
            var match = Regex.Match(line, @"\bXray\s+v?(\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.-]+)?)\b", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
            if (match.Success) return match.Groups[1].Value;
        }
        throw new InvalidDataException("The xray.exe next to this app does not report an Xray version. Extract the whole ZIP again.");
    }

    internal Task<CommandResult> ValidateAsync(RunSnapshot snapshot, CancellationToken token) => ExecuteAsync(BuildStartInfo(snapshot.WorkingDirectory, "run", "-test", "-format", "json", "-c", snapshot.Path), TimeSpan.FromSeconds(30), token);
    internal OwnedProcess Start(RunSnapshot snapshot, LogBuffer log)
    {
        snapshot.Verify();
        return new OwnedProcess(BuildStartInfo(snapshot.WorkingDirectory, "run", "-format", "json", "-c", snapshot.Path), log);
    }

    private static async Task<CommandResult> ExecuteAsync(ProcessStartInfo info, TimeSpan limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(limit);
        var log = new LogBuffer();
        var watch = Stopwatch.StartNew();
        // A short-lived version/test process may exit before job assignment. Fail closed on assignment failure.
        await using var child = new OwnedProcess(info, log);
        try
        {
            var exit = await child.WaitAsync(timeout.Token).ConfigureAwait(false);
            return new(exit, watch.Elapsed, log.ReadAfter(0).Lines);
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
        { throw new TimeoutException($"Xray did not finish within {limit.TotalSeconds:0} seconds. The PC may be busy, or antivirus may be checking xray.exe. Try again.", ex); }
    }
}
