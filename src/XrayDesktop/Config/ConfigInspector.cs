using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace XrayDesktop.Config;

// One local HTTP or SOCKS listener. Xray's "mixed" protocol is its SOCKS inbound
// under another name and is recorded as "socks".
internal sealed record Inbound(string Tag, string Protocol, IPAddress Address, int Port, bool Authenticated)
{
    internal string HostPort => string.Create(CultureInfo.InvariantCulture,
        $"{(Address.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{Address}]" : Address.ToString())}:{Port}");
    internal bool IsAnonymousLoopback => !Authenticated && Port is >= 1 and <= 65535 &&
        (Address.Equals(IPAddress.Loopback) || Address.Equals(IPAddress.IPv6Loopback));
}
internal sealed record Inspection(IReadOnlyList<Inbound> Endpoints, IReadOnlyList<string> Warnings, bool HasTun = false);

internal static class ConfigInspector
{
    internal static Inspection Inspect(byte[] bytes)
    {
        List<Inbound> endpoints = [];
        List<string> warnings = [];
        var hasTun = false;
        try
        {
            using var document = ConfigJson.Parse(bytes);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || HasDuplicates(root))
                return new([], ["Root is not an unambiguous JSON object; use native validation."]);
            if (!root.TryGetProperty("inbounds", out var array)) return new([], ["No inbounds declared."]);
            if (array.ValueKind != JsonValueKind.Array) return new([], ["inbounds is not an array."]);
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || HasDuplicates(item)) { warnings.Add("Ambiguous inbound ignored."); continue; }
                var protocol = ReadString(item, "protocol");
                if (protocol == "tun") { hasTun = true; warnings.Add("TUN is not supported by this controller."); continue; }
                var listen = ReadString(item, "listen");
                if (listen is not ("127.0.0.1" or "::1"))
                { warnings.Add("An inbound has an omitted, non-loopback or unsupported listen address; inspect exposure before starting."); continue; }
                if (protocol is not ("http" or "socks" or "mixed")) continue;
                if (!item.TryGetProperty("port", out var value) || !TryPort(value, out var port))
                { warnings.Add("An HTTP/SOCKS inbound has no single valid port."); continue; }
                if (item.TryGetProperty("streamSettings", out var stream) && (stream.ValueKind != JsonValueKind.Object || HasDuplicates(stream) || !OptionalStringIs(stream, "network", "tcp", "raw") || !OptionalStringIs(stream, "security", "none")))
                { warnings.Add("An inbound has unsupported transport/security for local endpoint selection."); continue; }
                endpoints.Add(new(ReadString(item, "tag") ?? "(untagged)", protocol == "mixed" ? "socks" : protocol, IPAddress.Parse(listen), port, RequiresLogin(item)));
            }
            var groups = endpoints.GroupBy(e => (e.Address, e.Port)).ToList();
            if (groups.Any(g => g.Count() > 1))
            { warnings.Add("Duplicate local endpoints omitted."); endpoints = groups.Where(g => g.Count() == 1).Select(g => g.Single()).ToList(); }
        }
        catch (JsonException) { warnings.Add("JSON inspection failed; Xray validation is authoritative."); }
        return new(endpoints, warnings, hasTun);
    }

    // Xray reads the account list from "users" or its older name "accounts".
    // Anything unclear counts as requiring a login, so it is never used unasked.
    private static bool RequiresLogin(JsonElement inbound)
    {
        if (!inbound.TryGetProperty("settings", out var settings)) return false;
        return settings.ValueKind != JsonValueKind.Object || HasDuplicates(settings) ||
            settings.TryGetProperty("users", out _) || settings.TryGetProperty("accounts", out _) || !OptionalStringIs(settings, "auth", "noauth");
    }

    private static bool OptionalStringIs(JsonElement obj, string key, params string[] allowed) => !obj.TryGetProperty(key, out var value) || (value.ValueKind == JsonValueKind.String && value.GetString() is string name && allowed.Contains(name));
    private static bool HasDuplicates(JsonElement obj) => obj.EnumerateObject().GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1);
    private static string? ReadString(JsonElement obj, string key) => obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    internal static bool TryPort(JsonElement value, out int port)
    {
        port = 0;
        return (value.ValueKind == JsonValueKind.Number ? value.TryGetInt32(out port) : value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out port)) && port is >= 1 and <= 65535;
    }
}
