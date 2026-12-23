using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace XrayDesktop.Config;

// Listener changes for the copy of a configuration that is about to run. The
// result is normalized JSON; tags, routing and unknown fields stay unchanged.
internal static class ConfigUpgrade
{
    internal const string DefaultHttpTag = "http-local";

    internal static byte[] AddLoopbackHttp(byte[] bytes, int port) => Edit(bytes, port, inbounds => inbounds.Add(new JsonObject
    {
        ["tag"] = UniqueTag(inbounds),
        ["listen"] = "127.0.0.1",
        ["port"] = port,
        ["protocol"] = "http"
    }));

    internal static byte[] UsePort(byte[] bytes, Inbound endpoint, int port) => Edit(bytes, port, inbounds =>
    {
        // The inspector reports only listeners with a unique address and port.
        var target = inbounds.OfType<JsonObject>().FirstOrDefault(item =>
            ItemString(item, "listen") == endpoint.Address.ToString() && ItemPort(item) == endpoint.Port)
            ?? throw new InvalidDataException("The selected listener could not be found in the configuration.");
        target["port"] = port;
    });

    // Only for measuring a server: nothing of the profile but its outbounds and
    // routing is used, so no listener of it can clash or be exposed.
    internal static byte[] OnlyLoopbackHttp(byte[] bytes, int port) => Edit(bytes, port, inbounds =>
    {
        inbounds.Clear();
        inbounds.Add(new JsonObject { ["tag"] = DefaultHttpTag, ["listen"] = "127.0.0.1", ["port"] = port, ["protocol"] = "http" });
    });

    private static byte[] Edit(byte[] bytes, int port, Action<JsonArray> change)
    {
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        try
        {
            var config = ConfigJson.ParseNode(bytes) as JsonObject ?? throw new InvalidDataException("The configuration root must be a JSON object.");
            change(Inbounds(config));
            return ConfigJson.Serialize(config);
        }
        catch (JsonException ex) { throw new InvalidDataException("The configuration is not valid JSON.", ex); }
        // JsonObject reports a repeated name only when that object is used.
        catch (ArgumentException ex) { throw new InvalidDataException("The configuration contains the same setting twice in one place.", ex); }
    }

    private static JsonArray Inbounds(JsonObject config)
    {
        switch (config["inbounds"])
        {
            case JsonArray existing: return existing;
            case null:
                var created = new JsonArray();
                config["inbounds"] = created;
                return created;
            default: throw new InvalidDataException("inbounds must be a JSON array.");
        }
    }
    private static string? ItemString(JsonObject item, string name) =>
        item[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    private static int? ItemPort(JsonObject item)
    {
        if (item["port"] is not JsonValue value) return null;
        if (value.TryGetValue<int>(out var number)) return number;
        return value.TryGetValue<string>(out var text) && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number) ? number : null;
    }
    private static string UniqueTag(JsonArray inbounds)
    {
        var used = inbounds.OfType<JsonObject>().Select(item => ItemString(item, "tag")).ToHashSet(StringComparer.Ordinal);
        var name = DefaultHttpTag;
        for (var suffix = 2; used.Contains(name); suffix++) name = $"{DefaultHttpTag}-{suffix}";
        return name;
    }
}
