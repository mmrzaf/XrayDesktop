using System.Diagnostics;
using XrayDesktop.Config;
using XrayDesktop.Windows;

namespace XrayDesktop.App;

// Milliseconds is null when the server could not be used; Problem says why.
internal sealed record ServerResult(Profile Profile, long? Milliseconds, string? Problem);

// Measures what matters to the user: the time until a real HTTPS request through
// each server is answered. Every server gets its own short-lived Xray with one
// private listener; Windows settings are never touched.
internal sealed class ServerTester(string baseDirectory, string dataDirectory)
{
    private const int AtOnce = 5;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private readonly Lock sync = new();
    private readonly HashSet<int> reserved = [];

    internal Task RunAsync(IReadOnlyList<Profile> profiles, Uri probe, IProgress<ServerResult> progress, CancellationToken token) =>
        Parallel.ForEachAsync(profiles, new ParallelOptions { MaxDegreeOfParallelism = AtOnce, CancellationToken = token },
            async (profile, cancel) => progress.Report(await TestAsync(profile, probe, cancel).ConfigureAwait(false)));

    internal static ServerResult? Fastest(IEnumerable<ServerResult> results) =>
        results.Where(r => r.Milliseconds is not null).MinBy(r => r.Milliseconds);

    private async Task<ServerResult> TestAsync(Profile profile, Uri probe, CancellationToken token)
    {
        var session = new SessionController(baseDirectory, dataDirectory);
        try
        {
            var port = ReservePort();
            var config = ConfigUpgrade.OnlyLoopbackHttp(ProfileStore.ReadConfig(profile.Path), port);
            var listener = ConfigInspector.Inspect(config).Endpoints.Single();
            await session.StartAsync(config, profile.ExistingWorkingDirectory(baseDirectory), listener, token).ConfigureAwait(false);
            var watch = Stopwatch.StartNew();
            await HttpProxyProbe.VerifyAsync(listener, probe, Limit, token).ConfigureAwait(false);
            return new(profile, watch.ElapsedMilliseconds, null);
        }
        catch (Exception ex) when (!token.IsCancellationRequested) { return new(profile, null, ErrorText.Describe(ex)); }
        finally { if (session.HasChild) await session.StopAsync().ConfigureAwait(false); }
    }

    private int ReservePort()
    {
        lock (sync)
        {
            var port = PortFinder.FindFree(reserved);
            reserved.Add(port);
            return port;
        }
    }
}
