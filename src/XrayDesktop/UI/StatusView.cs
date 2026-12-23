using XrayDesktop.App;
using XrayDesktop.Config;
using XrayDesktop.Windows;

namespace XrayDesktop.UI;

internal enum StatusTone { Idle, Working, Good, Problem }

// What the main screen says. The tunnel and the Windows proxy are separate facts,
// so "Connected" never claims that Windows uses the connection when it does not.
internal sealed record StatusView(string Title, string Detail, StatusTone Tone, string Button, string? Notice)
{
    internal static StatusView Create(ConnectionState state, ProxyState proxy, string? connectedProfile, TimeSpan? uptime, bool hasProfile) => state switch
    {
        ConnectionState.Connecting => new("Connecting…", "Starting Xray and testing the connection.", StatusTone.Working, "Cancel", null),
        ConnectionState.Disconnecting => new("Disconnecting…", "Restoring your previous Windows settings.", StatusTone.Working, "Disconnecting…", null),
        ConnectionState.Unstable => new("Connection problem", "The server is not answering. Pages may not load. Wait for it to recover, choose another profile, or disconnect.", StatusTone.Problem, "Disconnect", ActiveNotice(proxy)),
        ConnectionState.Connected when proxy == ProxyState.Managed =>
            new("Connected", $"Windows apps use “{connectedProfile}” · {Format(uptime)}", StatusTone.Good, "Disconnect", null),
        ConnectionState.Connected =>
            new("Connected, but not used by Windows", $"“{connectedProfile}” works, but Windows has other proxy settings.", StatusTone.Problem, "Disconnect", ActiveNotice(proxy)),
        _ => new("Not connected", hasProfile ? IdleDetail(proxy) : "Add a profile to get started.", StatusTone.Idle, "Connect", IdleNotice(proxy))
    };

    private static string IdleDetail(ProxyState proxy) => proxy switch
    {
        ProxyState.Unmanaged => "Windows is using its normal internet settings.",
        ProxyState.External => "Windows is using a proxy set by you or another program.",
        ProxyState.Conflict or ProxyState.RecoveryRequired or ProxyState.UnreadableRecord => "Your Windows proxy settings need attention.",
        _ => "Windows apps do not use the connection."
    };

    private static string? IdleNotice(ProxyState proxy) => proxy switch
    {
        ProxyState.Conflict => "Another program changed the Windows proxy settings while Xray Desktop was using them. Nothing was overwritten. Review them to choose which ones to keep.",
        ProxyState.RecoveryRequired => "Windows may still be set to the proxy of an earlier session of this app. Restore your previous settings to get back to normal.",
        ProxyState.UnreadableRecord => "The record of your previous Windows proxy settings cannot be read, so they cannot be restored automatically. Review them to continue.",
        _ => null
    };

    private static string? ActiveNotice(ProxyState proxy) => proxy switch
    {
        ProxyState.Conflict => IdleNotice(proxy),
        ProxyState.RecoveryRequired => "Something switched Windows back to your previous proxy settings, so apps are not using the connection. Disconnect and connect again.",
        ProxyState.UnreadableRecord => IdleNotice(proxy),
        _ => null
    };

    // Where other programs can reach the connection, and what this run changed.
    internal static string Listeners(RunPlan plan)
    {
        var addresses = plan.Endpoints.Where(e => e.IsAnonymousLoopback).Select(e => $"{(e.Protocol == "socks" ? "SOCKS" : "HTTP")} {e.HostPort}");
        return string.Join(" ", new[] { $"Programs with their own proxy setting can use {string.Join(" or ", addresses)}." }.Concat(plan.Adjustments));
    }

    private static string Format(TimeSpan? uptime) => uptime switch
    {
        null => "just now",
        { TotalHours: >= 1 } hours => $"{(int)hours.TotalHours} h {hours.Minutes:00} min",
        { } minutes => $"{minutes.Minutes} min {minutes.Seconds:00} s"
    };
}
