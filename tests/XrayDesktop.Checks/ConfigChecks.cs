using System.Text;
using System.Text.Json;
using XrayDesktop.Config;
using static XrayDesktop.Checks.Check;

namespace XrayDesktop.Checks;

internal static class ConfigChecks
{
    internal static (string Name, Action Run)[] All =>
    [
        ("HTTP listener upgrade preserves the profile and avoids duplicate tags", Upgrade),
        ("HTTP listener upgrade rejects invalid configuration roots", RejectInvalid),
        ("Port upgrade changes only the selected listener", UsePort),
        ("Untagged and mixed listeners can be moved", MoveUntagged),
        ("Speed test copy keeps outbounds and drops every listener", SpeedTestCopy),
        ("Configuration text is read leniently and written readably", JsonText),
        ("Editor text uses Windows lines and keeps the file's own format", Editing)
    ];

    private static void Upgrade()
    {
        var bytes = """
            {
              // The upgrade normalizes comments away, but must preserve the rest.
              "inbounds": [
                {"tag":"http-local","protocol":"socks","listen":"127.0.0.1","port":10808}
              ],
              "outbounds": [{"protocol":"freedom","tag":"direct"}]
            }
            """u8.ToArray();
        var updated = ConfigUpgrade.AddLoopbackHttp(bytes, 19090);
        using var document = JsonDocument.Parse(updated);
        var root = document.RootElement;
        var inbounds = root.GetProperty("inbounds");
        Assert(inbounds.GetArrayLength() == 2);
        var added = inbounds[1];
        Assert(added.GetProperty("protocol").GetString() == "http");
        Assert(added.GetProperty("tag").GetString() == "http-local-2");
        Assert(added.GetProperty("listen").GetString() == "127.0.0.1");
        Assert(added.GetProperty("port").GetInt32() == 19090);
        Assert(root.GetProperty("outbounds")[0].GetProperty("tag").GetString() == "direct");
        var inspection = ConfigInspector.Inspect(updated);
        Assert(inspection.Endpoints.Any(endpoint => endpoint.Protocol == "http" && endpoint.Port == 19090));
    }

    private static void RejectInvalid()
    {
        Throws<InvalidDataException>(() => ConfigUpgrade.AddLoopbackHttp("[]"u8.ToArray(), 19090));
        Throws<InvalidDataException>(() => ConfigUpgrade.AddLoopbackHttp("""{"inbounds":{}}"""u8.ToArray(), 19090));
        Throws<InvalidDataException>(() => ConfigUpgrade.AddLoopbackHttp("{"u8.ToArray(), 19090));
        Throws<ArgumentOutOfRangeException>(() => ConfigUpgrade.AddLoopbackHttp("""{"inbounds":[]}"""u8.ToArray(), 0));
    }

    private static void MoveUntagged()
    {
        var bytes = """{"inbounds":[{"protocol":"mixed","listen":"127.0.0.1","port":"10808"},{"protocol":"http","listen":"::1","port":10808}]}"""u8.ToArray();
        var updated = ConfigInspector.Inspect(ConfigUpgrade.UsePort(bytes, ConfigInspector.Inspect(bytes).Endpoints[0], 19091));
        Assert(updated.Endpoints.Count == 2 && updated.Endpoints[0].Port == 19091 && updated.Endpoints[1].Port == 10808);
    }

    private static void SpeedTestCopy()
    {
        var bytes = """{"inbounds":[{"protocol":"tun"},{"protocol":"http","listen":"0.0.0.0","port":80}],"outbounds":[{"protocol":"vless","tag":"x"}],"routing":{"rules":[{}]}}"""u8.ToArray();
        var copy = ConfigUpgrade.OnlyLoopbackHttp(bytes, 19092);
        var inspection = ConfigInspector.Inspect(copy);
        Assert(!inspection.HasTun && inspection.Warnings.Count == 0 && inspection.Endpoints.Single() is { Protocol: "http", Port: 19092, IsAnonymousLoopback: true });
        using var document = JsonDocument.Parse(copy);
        Assert(document.RootElement.GetProperty("outbounds")[0].GetProperty("tag").GetString() == "x" && document.RootElement.GetProperty("routing").GetProperty("rules").GetArrayLength() == 1);
    }

    private static void JsonText()
    {
        var bytes = ConfigJson.WithBom("""{ /* note */ "inbounds": [], "remarks": "سرور ۱", }"""u8.ToArray());
        var written = Encoding.UTF8.GetString(ConfigUpgrade.AddLoopbackHttp(bytes, 19090));
        Assert(written.Contains("سرور ۱", StringComparison.Ordinal));
        Throws<JsonException>(() => ConfigJson.Parse([(byte)'"', 0xff, (byte)'"']));
        Throws<InvalidDataException>(() => ConfigUpgrade.AddLoopbackHttp("""{"inbounds":[],"inbounds":[]}"""u8.ToArray(), 19090));
    }

    private static void Editing()
    {
        var unix = "{\n  \"a\": 1\n}\n"u8.ToArray();
        var config = new EditableConfig(unix);
        Assert(config.Text == "{\r\n  \"a\": 1\r\n}\r\n" && ReferenceEquals(config.ToBytes(config.Text), unix));
        Assert(config.ToBytes(config.Text.Replace('1', '2')).AsSpan().SequenceEqual("{\n  \"a\": 2\n}\n"u8));
        var windows = new EditableConfig(ConfigJson.WithBom("{\r\n}"u8.ToArray()));
        Assert(windows.Text == "{\r\n}" && windows.ToBytes("{\r\n }").AsSpan().SequenceEqual(ConfigJson.WithBom("{\r\n }"u8.ToArray())));
        Throws<InvalidDataException>(() => new EditableConfig([0xff, 0xfe, 0x7b]));
    }

    private static void UsePort()
    {
        var bytes = """
            {"inbounds":[
              {"tag":"socks","protocol":"socks","listen":"127.0.0.1","port":10808},
              {"tag":"http","protocol":"http","listen":"127.0.0.1","port":10809}
            ],"outbounds":[{"tag":"direct","protocol":"freedom"}]}
            """u8.ToArray();
        var inspection = ConfigInspector.Inspect(bytes);
        var updated = ConfigUpgrade.UsePort(bytes, inspection.Endpoints[0], 19091);
        var changed = ConfigInspector.Inspect(updated);
        Assert(changed.Endpoints.Any(endpoint => endpoint.Tag == "socks" && endpoint.Port == 19091));
        Assert(changed.Endpoints.Any(endpoint => endpoint.Tag == "http" && endpoint.Port == 10809));
        Throws<InvalidDataException>(() => ConfigUpgrade.UsePort(bytes, new Inbound("missing", "http", System.Net.IPAddress.Loopback, 19999, false), 19091));
    }
}
