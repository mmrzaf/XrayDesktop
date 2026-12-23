using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using XrayDesktop.Config;

namespace XrayDesktop.App;

// The configuration Xray will actually run plus the anonymous HTTP loopback
// listener the Windows proxy points at. Only this run copy is adjusted; the
// user's profile file is never touched.
internal sealed record RunPlan(byte[] Config, Inbound Http, IReadOnlyList<Inbound> Endpoints, IReadOnlyList<string> Warnings, IReadOnlyList<string> Adjustments)
{
    internal static RunPlan Prepare(byte[] config, Func<int, bool> portInUse, Func<ISet<int>, int> freePort)
    {
        var adjustments = new List<string>();
        var inspection = ConfigInspector.Inspect(config);
        if (inspection.HasTun) throw new InvalidOperationException("This profile uses a TUN interface, which Xray Desktop does not support. Remove the tun inbound from the profile, or run it with a tool made for TUN.");
        // Move any listener whose port is taken so Xray does not fail to bind.
        foreach (var endpoint in inspection.Endpoints.Where(e => portInUse(e.Port)))
        {
            var port = freePort(Ports(inspection));
            config = ConfigUpgrade.UsePort(config, endpoint, port);
            adjustments.Add($"Port {endpoint.Port} was in use, so {endpoint.Protocol.ToUpperInvariant()} uses port {port} this time.");
            inspection = ConfigInspector.Inspect(config);
        }
        var http = inspection.Endpoints.FirstOrDefault(IsUsable);
        if (http is null)
        {
            var port = freePort(Ports(inspection));
            config = ConfigUpgrade.AddLoopbackHttp(config, port);
            inspection = ConfigInspector.Inspect(config);
            http = inspection.Endpoints.FirstOrDefault(e => IsUsable(e) && e.Port == port)
                ?? throw new InvalidOperationException("A local HTTP listener could not be added to this profile. Check its \"inbounds\" section.");
            adjustments.Add($"This profile has no local HTTP listener, so one was added on port {port} for this session.");
        }
        return new(config, http, inspection.Endpoints, inspection.Warnings, adjustments);

        static bool IsUsable(Inbound endpoint) => endpoint is { Protocol: "http", Authenticated: false };
        static HashSet<int> Ports(Inspection inspection) => inspection.Endpoints.Select(e => e.Port).ToHashSet();
    }

    internal static RunPlan Prepare(byte[] config) => Prepare(config, PortFinder.InUse, PortFinder.FindFree);
}

internal static class PortFinder
{
    // Trying to listen also finds ports that Windows reserves (Hyper-V, WSL)
    // although no program is using them.
    internal static bool InUse(int port) => Listening().Contains(port) || !CanListen(port);

    internal static int FindFree(ISet<int> avoid)
    {
        var listening = Listening();
        for (var port = ShareLink.DefaultHttpPort; port <= 11999; port++)
            if (!avoid.Contains(port) && !listening.Contains(port) && CanListen(port)) return port;
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var fallback = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        if (!avoid.Contains(fallback)) return fallback;
        throw new InvalidOperationException("Could not find a free local port. Close other proxy apps and try again.");
    }

    private static HashSet<int> Listening() =>
        IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(listener => listener.Port).ToHashSet();

    private static bool CanListen(int port)
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (SocketException) { return false; }
    }
}
