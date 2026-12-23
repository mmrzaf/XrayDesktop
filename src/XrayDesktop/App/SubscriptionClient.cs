using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using XrayDesktop.Config;
using XrayDesktop.Diagnostics;

namespace XrayDesktop.App;

// Downloads a provider's server list. Through the tunnel while connected, because
// the address is often blocked without it; otherwise the way Windows would.
internal static class SubscriptionClient
{
    private const int MaxBytes = 4 * 1024 * 1024;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    internal static bool TryParse(string text, out Uri address)
    {
        // Only https: the address and the answer both contain the user's access keys.
        var valid = Uri.TryCreate(text.Trim(), UriKind.Absolute, out var parsed) && parsed.Scheme == Uri.UriSchemeHttps && parsed.Host.Length > 0;
        address = valid ? parsed! : new Uri("https://invalid.invalid/");
        return valid;
    }

    internal static async Task<ServerList> DownloadAsync(Uri address, Inbound? tunnel, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(Limit);
        using var handler = tunnel is null ? new SocketsHttpHandler() : NetworkProbes.CreateHandler(tunnel);
        handler.AllowAutoRedirect = true; handler.MaxAutomaticRedirections = 5; handler.UseCookies = false;
        handler.AutomaticDecompression = DecompressionMethods.All;
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = MaxBytes };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("XrayDesktop", Bootstrap.Version));
        try
        {
            using var response = await client.GetAsync(address, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"{address.Host} answered with HTTP {(int)response.StatusCode}. The subscription may have expired; ask your provider for a new link.");
            var bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
            return ShareLink.ParseSubscription(Encoding.UTF8.GetString(bytes));
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
        { throw new TimeoutException($"{address.Host} did not answer within {Limit.TotalSeconds:0} seconds. {Advice(tunnel)}", ex); }
        catch (HttpRequestException ex)
        { throw new IOException($"The server list could not be downloaded from {address.Host}. {Advice(tunnel)}", ex); }
    }

    private static string Advice(Inbound? tunnel) => tunnel is null
        ? "Check your internet. If the address is blocked on your network, connect with a working profile first and update again."
        : "Try again, or disconnect and update without the tunnel.";
}
