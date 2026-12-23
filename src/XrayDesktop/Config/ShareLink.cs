using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace XrayDesktop.Config;

internal sealed record SharedProfile(string Name, byte[] Config);
internal sealed record ServerList(IReadOnlyList<SharedProfile> Profiles, int Skipped);

// Turns the share links people actually receive (vless://, vmess://, trojan://,
// ss://) into a complete Xray client configuration. Anything Xray needs that the
// link asks for is carried over; what Xray cannot do is rejected with a plain
// message instead of guessed, because a half-understood link only fails later.
internal static class ShareLink
{
    internal const int DefaultSocksPort = 10808, DefaultHttpPort = 10809;
    private const int MaxLinks = 100, MaxLinkLength = 16 * 1024, MaxNameLength = 80;
    private static readonly string[] Schemes = ["vless://", "vmess://", "trojan://", "ss://"];

    internal static bool LooksLikeLink(string text) =>
        Schemes.Any(scheme => text.Trim().StartsWith(scheme, StringComparison.OrdinalIgnoreCase));

    // One link per line; blank lines are ignored. Fails on the first bad line so a
    // partial paste never silently drops a server.
    internal static IReadOnlyList<SharedProfile> ParseMany(string text)
    {
        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length is 0 or > MaxLinks) throw new FormatException($"Paste between 1 and {MaxLinks} links.");
        var profiles = new List<SharedProfile>(lines.Length);
        foreach (var line in lines)
        {
            try { profiles.Add(Parse(line)); }
            catch (FormatException ex) when (lines.Length > 1)
            { throw new FormatException($"Link {profiles.Count + 1} of {lines.Length}: {ex.Message} Nothing was added.", ex); }
        }
        return profiles;
    }

    // A subscription answer: links one per line, usually base64 encoded as a whole.
    // Providers mix in servers for other apps, so those are counted, not fatal.
    internal static ServerList ParseSubscription(string text)
    {
        text = text.Trim().TrimStart('\uFEFF');
        if (!text.Contains("://", StringComparison.Ordinal))
        {
            try { text = DecodeBase64(string.Concat(text.Where(c => !char.IsWhiteSpace(c)))); }
            catch (Exception ex) when (ex is FormatException or DecoderFallbackException)
            { throw new FormatException("This address did not return a list of share links. Ask your provider for the subscription link meant for v2rayN or Xray.", ex); }
        }
        var profiles = new List<SharedProfile>();
        var skipped = 0;
        foreach (var line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(l => l.Contains("://", StringComparison.Ordinal)))
        {
            try { profiles.Add(Parse(line)); }
            catch (FormatException) { skipped++; }
        }
        if (profiles.Count == 0) throw new FormatException("This subscription contains no server that Xray Desktop can use.");
        return new(profiles, skipped);
    }

    internal static SharedProfile Parse(string link)
    {
        link = link.Trim();
        if (link.Length > MaxLinkLength) throw new FormatException("The link is too long.");
        var scheme = Schemes.FirstOrDefault(s => link.StartsWith(s, StringComparison.OrdinalIgnoreCase))
            ?? throw new FormatException("Unsupported link. Use a vless://, vmess://, trojan:// or ss:// link.");
        var (name, outbound) = scheme switch
        {
            "vless://" => ParseUri(link, "vless"),
            "trojan://" => ParseUri(link, "trojan"),
            "ss://" => ParseShadowsocks(link),
            _ => link.Split('#')[0].Contains('@') ? ParseUri(link, "vmess") : ParseVmess(link)
        };
        return new(name, BuildConfig(outbound));
    }

    private static byte[] BuildConfig(JsonObject outbound)
    {
        outbound["tag"] = "proxy";
        var config = new JsonObject
        {
            ["log"] = new JsonObject { ["loglevel"] = "warning" },
            ["inbounds"] = new JsonArray
            {
                new JsonObject { ["tag"] = "socks-local", ["listen"] = "127.0.0.1", ["port"] = DefaultSocksPort, ["protocol"] = "socks", ["settings"] = new JsonObject { ["auth"] = "noauth", ["udp"] = true } },
                new JsonObject { ["tag"] = ConfigUpgrade.DefaultHttpTag, ["listen"] = "127.0.0.1", ["port"] = DefaultHttpPort, ["protocol"] = "http", ["settings"] = new JsonObject() }
            },
            ["outbounds"] = new JsonArray
            {
                outbound,
                new JsonObject { ["tag"] = "direct", ["protocol"] = "freedom", ["settings"] = new JsonObject() }
            },
            ["routing"] = new JsonObject
            {
                // Names are never resolved here to choose a route. Censored networks
                // answer blocked names with private addresses, which would send
                // exactly those sites around the tunnel, and every lookup would
                // show the network which site is being opened.
                ["domainStrategy"] = "AsIs",
                ["rules"] = new JsonArray
                {
                    new JsonObject { ["type"] = "field", ["domain"] = new JsonArray("geosite:private"), ["outboundTag"] = "direct" },
                    new JsonObject { ["type"] = "field", ["ip"] = new JsonArray("geoip:private"), ["outboundTag"] = "direct" }
                }
            }
        };
        return ConfigJson.Serialize(config);
    }

    // The common form: scheme://secret@server:port?parameters#name
    private static (string Name, JsonObject Outbound) ParseUri(string link, string protocol)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.DnsSafeHost) || uri.Port is < 1 or > 65535)
            throw new FormatException($"This {protocol} link is incomplete (server or port missing).");
        var secret = Uri.UnescapeDataString(uri.UserInfo);
        if (secret.Length == 0) throw new FormatException($"This {protocol} link has no user id or password.");
        var query = ParseQuery(uri.Query);
        var address = uri.DnsSafeHost;
        var settings = protocol switch
        {
            "vless" => Vnext(address, uri.Port, VlessUser(secret, query)),
            "vmess" => Vnext(address, uri.Port, VmessUser(secret, query.GetValueOrDefault("encryption"))),
            _ => Servers(new JsonObject { ["address"] = address, ["port"] = uri.Port, ["password"] = secret })
        };
        var stream = BuildStream(query, defaultSecurity: protocol == "trojan" ? "tls" : "none");
        return (DisplayName(uri.Fragment, address, uri.Port), Outbound(protocol, settings, stream));
    }

    private static JsonObject VlessUser(string id, Dictionary<string, string> query)
    {
        if (!Guid.TryParse(id, out _)) throw new FormatException("The vless user id is not a valid UUID.");
        var user = new JsonObject { ["id"] = id, ["encryption"] = query.GetValueOrDefault("encryption") is { Length: > 0 } enc ? enc : "none" };
        if (query.GetValueOrDefault("flow") is { Length: > 0 } flow) user["flow"] = flow;
        return user;
    }
    private static JsonObject VmessUser(string id, string? security)
    {
        if (!Guid.TryParse(id, out _)) throw new FormatException("The vmess user id is not a valid UUID.");
        return new JsonObject { ["id"] = id, ["security"] = string.IsNullOrEmpty(security) ? "auto" : security };
    }
    private static JsonObject Vnext(string address, int port, JsonObject user) => new()
    { ["vnext"] = new JsonArray(new JsonObject { ["address"] = address, ["port"] = port, ["users"] = new JsonArray(user) }) };
    private static JsonObject Servers(JsonObject server) => new() { ["servers"] = new JsonArray(server) };
    private static JsonObject Outbound(string protocol, JsonObject settings, JsonObject stream) => new()
    { ["protocol"] = protocol, ["settings"] = settings, ["streamSettings"] = stream };

    // The older vmess form: base64 JSON whose short field names mean different
    // things per transport. They are renamed to the parameters the other links use.
    private static (string Name, JsonObject Outbound) ParseVmess(string link)
    {
        JsonObject json;
        try
        {
            var payload = DecodeBase64(link["vmess://".Length..].Split('#')[0]);
            json = JsonNode.Parse(payload) as JsonObject ?? throw new FormatException();
            // The first use of the object reports a repeated name as an ArgumentException.
            if (json.Count == 0) throw new FormatException();
        }
        catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException)
        { throw new FormatException("This vmess link is not valid (it should contain base64 JSON)."); }
        string Text(string key) => json[key] switch { JsonValue v when v.TryGetValue<string>(out var s) => s, JsonValue v => v.ToString(), _ => "" };
        var address = Text("add");
        if (!int.TryParse(Text("port"), NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535 || address.Length == 0)
            throw new FormatException("This vmess link is incomplete (server or port is wrong).");
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["type"] = Text("net"), ["security"] = Text("tls"), ["sni"] = Text("sni"), ["alpn"] = Text("alpn"), ["fp"] = Text("fp"),
            ["pcs"] = Text("pcs"), ["vcn"] = Text("vcn"), ["host"] = Text("host"), ["authority"] = Text("host"),
            ["path"] = Text("path"), ["serviceName"] = Text("path"), ["seed"] = Text("path"),
            ["headerType"] = Text("type"), ["mode"] = Text("type")
        };
        // "none" is this format's filler for "no header"; it is not a transport mode.
        if (query["mode"] == "none") query["mode"] = "";
        return (DisplayName(Text("ps"), address, port), Outbound("vmess", Vnext(address, port, VmessUser(Text("id"), Text("scy"))), BuildStream(query, "none")));
    }

    private static (string Name, JsonObject Outbound) ParseShadowsocks(string link)
    {
        var body = link["ss://".Length..];
        var (withQuery, fragment) = SplitAt(body, '#');
        var (server, queryText) = SplitAt(withQuery, '?');
        string credentials, hostPort;
        try
        {
            // Either user@host:port with encoded credentials, or everything encoded.
            if (!server.Contains('@')) server = DecodeBase64(server);
            var at = server.LastIndexOf('@');
            if (at < 0) throw new FormatException();
            credentials = Uri.UnescapeDataString(server[..at]); hostPort = server[(at + 1)..];
            if (!credentials.Contains(':')) credentials = DecodeBase64(credentials);
        }
        catch (Exception ex) when (ex is FormatException or DecoderFallbackException)
        { throw new FormatException("This ss link is not valid."); }
        var colon = credentials.IndexOf(':');
        if (colon <= 0 || colon == credentials.Length - 1) throw new FormatException("This ss link has no method or password.");
        if (!Uri.TryCreate("ss://" + hostPort, UriKind.Absolute, out var endpoint) || string.IsNullOrEmpty(endpoint.DnsSafeHost) || endpoint.Port is < 1 or > 65535)
            throw new FormatException("This ss link is incomplete (server or port missing).");
        var query = ParseQuery(queryText);
        if (query.GetValueOrDefault("plugin") is { Length: > 0 } plugin)
            throw new FormatException($"This ss link needs the plugin '{plugin.Split(';')[0]}', which Xray does not include. Ask for a link without a plugin.");
        var settings = Servers(new JsonObject { ["address"] = endpoint.DnsSafeHost, ["port"] = endpoint.Port, ["method"] = credentials[..colon], ["password"] = credentials[(colon + 1)..] });
        return (DisplayName(fragment, endpoint.DnsSafeHost, endpoint.Port), Outbound("shadowsocks", settings, BuildStream(query, "none")));
    }

    private static JsonObject BuildStream(Dictionary<string, string> query, string defaultSecurity)
    {
        string Get(string key) => query.GetValueOrDefault(key) ?? "";
        var network = Get("type").ToLowerInvariant() switch
        {
            "" or "tcp" or "raw" => "tcp",
            "ws" or "websocket" => "ws",
            "grpc" => "grpc",
            "httpupgrade" => "httpupgrade",
            "xhttp" or "splithttp" => "xhttp",
            "kcp" or "mkcp" => "kcp",
            "h2" or "h3" or "http" or "quic" => throw new FormatException($"This link uses the '{Get("type")}' transport, which Xray no longer supports. Ask for a newer link."),
            _ => throw new FormatException($"The transport '{Get("type")}' is not supported.")
        };
        var security = Get("security").ToLowerInvariant() is { Length: > 0 } s ? s : defaultSecurity;
        var stream = new JsonObject { ["network"] = network, ["security"] = security };
        var host = Get("host");
        var path = Get("path") is { Length: > 0 } given ? given : "/";
        switch (network)
        {
            case "tcp" when Get("headerType") == "http":
                stream["tcpSettings"] = new JsonObject { ["header"] = new JsonObject { ["type"] = "http", ["request"] = new JsonObject
                {
                    ["path"] = List(path), ["headers"] = new JsonObject { ["Host"] = List(host) }
                } } };
                break;
            case "ws" or "httpupgrade":
                stream[network + "Settings"] = With(new JsonObject { ["path"] = path }, "host", host);
                break;
            case "grpc":
                stream["grpcSettings"] = With(new JsonObject { ["serviceName"] = Get("serviceName"), ["multiMode"] = Get("mode") == "multi" }, "authority", Get("authority"));
                break;
            case "xhttp":
                var xhttp = With(With(new JsonObject { ["path"] = path }, "host", host), "mode", Get("mode"));
                if (Get("extra").Length > 0) xhttp["extra"] = JsonParameter("extra", Get("extra"));
                stream["xhttpSettings"] = xhttp;
                break;
            case "kcp":
                stream["kcpSettings"] = With(new JsonObject { ["header"] = new JsonObject { ["type"] = Get("headerType") is { Length: > 0 } header ? header : "none" } }, "seed", Get("seed"));
                break;
        }
        switch (security)
        {
            case "none": break;
            case "tls":
                // A request to skip certificate checks (allowInsecure) is not carried
                // over: Xray removed it, and checking normally is the safe reading.
                var tls = new JsonObject { ["serverName"] = Get("sni") is { Length: > 0 } sni ? sni : host };
                With(tls, "fingerprint", Get("fp"));
                if (Get("alpn").Length > 0) tls["alpn"] = List(Get("alpn"));
                With(tls, "pinnedPeerCertSha256", Get("pcs"));
                With(tls, "verifyPeerCertByName", Get("vcn"));
                With(tls, "echConfigList", Get("ech"));
                stream["tlsSettings"] = tls;
                break;
            case "reality":
                if (Get("pbk").Length == 0) throw new FormatException("This REALITY link has no public key (pbk).");
                stream["realitySettings"] = With(new JsonObject
                {
                    ["serverName"] = Get("sni"), ["fingerprint"] = Get("fp") is { Length: > 0 } fp ? fp : "chrome",
                    ["publicKey"] = Get("pbk"), ["shortId"] = Get("sid"), ["spiderX"] = Get("spx")
                }, "mldsa65Verify", Get("pqv"));
                break;
            default: throw new FormatException($"The security mode '{security}' is not supported.");
        }
        if (Get("fm").Length > 0) stream["finalmask"] = JsonParameter("fm", Get("fm"));
        return stream;
    }

    private static JsonObject With(JsonObject target, string key, string value)
    {
        if (value.Length > 0) target[key] = value;
        return target;
    }
    private static JsonArray List(string value) =>
        new(value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(item => (JsonNode?)item).ToArray());
    private static JsonObject JsonParameter(string name, string value)
    {
        try { return JsonNode.Parse(value) as JsonObject ?? throw new JsonException(); }
        catch (JsonException) { throw new FormatException($"This link is damaged: its '{name}' part is not valid JSON."); }
    }

    // Values are percent-encoded, not form-encoded: a plus sign is a plus sign.
    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var (key, value) = SplitAt(pair, '=');
            result[Uri.UnescapeDataString(key)] = Uri.UnescapeDataString(value);
        }
        return result;
    }
    private static (string Before, string After) SplitAt(string text, char separator)
    {
        var index = text.IndexOf(separator);
        return index < 0 ? (text, "") : (text[..index], text[(index + 1)..]);
    }

    private static string DisplayName(string text, string host, int port)
    {
        var name = new string(Uri.UnescapeDataString(text.TrimStart('#')).Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (name.Length == 0) return string.Create(CultureInfo.InvariantCulture, $"{host}:{port}");
        if (name.Length <= MaxNameLength) return name;
        // Names often start or end with a flag; never cut an emoji in half.
        return name[..(char.IsHighSurrogate(name[MaxNameLength - 1]) ? MaxNameLength - 1 : MaxNameLength)];
    }

    private static string DecodeBase64(string value)
    {
        value = value.Trim().Replace('-', '+').Replace('_', '/').TrimEnd('=');
        value = value.PadRight(value.Length + (4 - value.Length % 4) % 4, '=');
        return new UTF8Encoding(false, true).GetString(Convert.FromBase64String(value));
    }
}
