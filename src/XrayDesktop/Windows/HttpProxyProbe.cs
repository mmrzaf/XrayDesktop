using System.Net.Http;
using XrayDesktop.Config;
using XrayDesktop.Diagnostics;

namespace XrayDesktop.Windows;

// Proves that traffic passes through the server: one HTTPS request through the
// local listener, with no way around it. Failures carry the text the user sees.
internal static class HttpProxyProbe
{
    private const string Advice = "Check that your internet works and that the link or server is still valid.";

    internal static async Task VerifyAsync(Inbound endpoint, Uri destination, TimeSpan limit, CancellationToken token)
    {
        if (endpoint.Protocol != "http") throw new InvalidOperationException("HTTP listener required.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(limit);
        int status;
        try { status = await NetworkProbes.HttpsAsync(destination, endpoint, timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
        { throw new TimeoutException($"Xray started, but the server did not answer within {limit.TotalSeconds:0.#} seconds. {Advice}", ex); }
        catch (HttpRequestException ex)
        { throw new IOException($"Xray started, but the test request could not get through the server. {Advice}", ex); }
        if (status is < 200 or >= 300)
            throw new InvalidOperationException($"The test page {destination.Host} answered with HTTP {status} instead of success, so the connection was not used. The server may be expired or blocked, or the test address on the Diagnostics tab may be wrong.");
    }
}
