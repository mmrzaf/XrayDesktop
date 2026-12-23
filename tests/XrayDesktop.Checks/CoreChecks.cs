using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.Http;
using System.Text;
using XrayDesktop.App;
using XrayDesktop.Config;
using XrayDesktop.Core;
using XrayDesktop.Diagnostics;
using XrayDesktop.Storage;
using XrayDesktop.Windows;
using static XrayDesktop.Checks.Check;

namespace XrayDesktop.Checks;

internal static class CoreChecks
{
    internal static (string Name, Action Run)[] All =>
    [
        ("JSONC discovery preserves dynamic ports and IPv6", Inspect),
        ("Unsafe or ambiguous endpoints are not selected", UnsafeEndpoints),
        ("Malformed JSON inspection is advisory", () => Assert(ConfigInspector.Inspect("{"u8.ToArray()).Warnings.Count > 0)),
        ("Run snapshot is immutable and cleaned", Snapshot),
        ("Snapshots of a crashed run are removed at the next start", StaleSnapshots),
        ("Log buffer bounds count and line length", Logs),
        ("Log buffer returns only the requested sources", LogSources),
        ("Core version parser and command arguments", Commands),
        ("Leftover Xray environment variables never reach the core", CoreEnvironment),
        ("Core output is reduced to its readable cause", CoreCause),
        ("Missing core fails without launch", MissingCore),
        ("Windows TCP listener owner lookup", ListenerOwners),
        ("Owned child exits and drains streams", ChildExit),
        ("Owned child is terminated on disposal", ChildStop)
    ];

    private static void Inspect()
    {
        var bytes = """
            { // comment
              "inbounds": [
                {"tag":"http-a","protocol":"http","listen":"127.0.0.1","port":43210},
                {"tag":"socks-b","protocol":"socks","listen":"::1","port":"54321","settings":{"auth":"noauth"}},
              ], "unknown":true,
            }
            """u8.ToArray();
        var inspection = ConfigInspector.Inspect(bytes);
        Assert(inspection.Endpoints.Count == 2 && inspection.Warnings.Count == 0);
        Assert(inspection.Endpoints[0].Port == 43210 && inspection.Endpoints[1].Address.Equals(IPAddress.IPv6Loopback));
    }
    private static void UnsafeEndpoints()
    {
        var bytes = """
            {"inbounds":[
              {"protocol":"http","port":1234},
              {"protocol":"http","listen":"0.0.0.0","port":1235},
              {"protocol":"socks","listen":"127.0.0.1","port":"1-2"},
              {"protocol":"http","listen":"127.0.0.1","port":5678,"settings":{"accounts":[{}]}},
              {"protocol":"mixed","listen":"127.0.0.1","port":5679,"settings":{"users":[{}]}},
              {"protocol":"http","listen":"127.0.0.1","port":9876,"port":9877},
              {"protocol":"http","listen":"127.0.0.1","port":5432,"streamSettings":{"network":"ws"}}
            ]}
            """u8.ToArray();
        var inspection = ConfigInspector.Inspect(bytes);
        Assert(inspection.Endpoints.Count == 2 && inspection.Endpoints.All(e => e.Authenticated) && inspection.Endpoints[1].Protocol == "socks" && inspection.Warnings.Count == 5);
    }
    private static void Snapshot() => WithDirectory(root =>
    {
        string path;
        using (var snapshot = new RunSnapshot(root, "{}"u8.ToArray(), root))
        {
            path = snapshot.Path; snapshot.Verify(); File.WriteAllText(path, "modified"); Throws<InvalidDataException>(snapshot.Verify);
        }
        Assert(!File.Exists(path));
    });
    private static void StaleSnapshots() => WithDirectory(root =>
    {
        var abandoned = new RunSnapshot(root, "{}"u8.ToArray(), root);
        var foreign = Path.Combine(root, "runtime", "notes"); Directory.CreateDirectory(foreign);
        Assert(File.Exists(abandoned.Path));
        Assert(RunSnapshot.RemoveStale(root) == 1 && !File.Exists(abandoned.Path) && Directory.Exists(foreign));
        Assert(RunSnapshot.RemoveStale(Path.Combine(root, "missing")) == 0);
    });
    private static void LogSources()
    {
        var log = new LogBuffer(); log.Add("app", "one"); var start = log.ReadAfter(0).Id; log.Add("stdout", "two"); log.Add("app", "three"); log.Add("stderr", "four");
        var lines = log.ReadAfter(start, "stdout", "stderr").Lines;
        Assert(lines.Length == 2 && lines[0].EndsWith("two", StringComparison.Ordinal) && lines[1].EndsWith("four", StringComparison.Ordinal));
    }
    private static void Logs()
    {
        var log = new LogBuffer();
        for (var i = 0; i < 6000; i++) log.Add("test", new string('x', 5000));
        var batch = log.ReadAfter(0); Assert(batch.Lines.Length <= 5000 && batch.Lines.Sum(l => l.Length) <= 2 * 1024 * 1024);
        Assert(batch.Lines.All(l => l.Length < 4200)); Assert(log.ReadAfter(batch.Id).Lines.Length == 0); log.Clear(); Assert(log.ReadAfter(0).Lines.Length == 0);
    }
    private static void Commands() => WithDirectory(root =>
    {
        Assert(XrayProcess.ParseVersion(["Xray 26.11.9 (Xray, Penetrates Everything.)"]) == Bootstrap.TargetCoreVersion);
        Throws<InvalidDataException>(() => XrayProcess.ParseVersion(["other 26.11.9"]));
        var core = new XrayProcess(root); var config = Path.Combine(root, "config space.json"); var info = core.BuildStartInfo(root, "run", "-c", config);
        Assert(info.FileName == Path.Combine(root, "xray.exe") && info.ArgumentList.SequenceEqual(new[] { "run", "-c", config }) && !info.UseShellExecute);
    });
    private static void CoreEnvironment() => WithDirectory(root =>
    {
        string[] names = ["XRAY_LOCATION_CONFDIR", "xray.location.asset", "XRAY_JSON_STRICT"];
        foreach (var name in names) Environment.SetEnvironmentVariable(name, "leftover");
        try
        {
            var environment = new XrayProcess(root).BuildStartInfo(root, "version").Environment;
            Assert(!environment.Values.Contains("leftover") && environment["XRAY_LOCATION_ASSET"] == root);
        }
        finally { foreach (var name in names) Environment.SetEnvironmentVariable(name, null); }
    });
    private static void CoreCause()
    {
        const string prefix = "08:11:15 [stdout] Failed to start: main: failed to load config files: [C:\\x\\config.json] > ";
        Assert(CoreOutput.Cause(["08:11:14 [stdout] banner", prefix + "infra/conf: failed to build outbound config with tag proxy > infra/conf: vless without TLS is prohibited", " "]) == "vless without TLS is prohibited");
        Assert(CoreOutput.Cause([prefix + "common/geodata: failed to check code X from geosite.dat > EOF"]) == "failed to check code X from geosite.dat (EOF)");
        Assert(CoreOutput.Cause(["Failed to start: simple failure"]) == "simple failure");
        // Warnings mention errors too; they are not the reason Xray ended.
        Assert(CoreOutput.Cause(["2026/01/02 10:00:00 [Warning] common/errors: The feature is deprecated"]) is null && CoreOutput.Cause([]) is null);
    }
    private static void MissingCore() => WithDirectory(root =>
    {
        var session = new SessionController(root, root);
        Throws<FileNotFoundException>(() => session.CheckAsync(CancellationToken.None).GetAwaiter().GetResult()); Assert(session.State == CoreState.Missing && !session.HasChild);
    });
    private static void ListenerOwners()
    {
        foreach (var address in new[] { IPAddress.Loopback, IPAddress.IPv6Loopback })
        {
            using var listener = new TcpListener(address, 0); listener.Start();
            var endpoint = new Inbound("test", "http", address, ((IPEndPoint)listener.LocalEndpoint).Port, false);
            Assert(TcpListeners.IsOwned(endpoint, Environment.ProcessId)); Assert(!TcpListeners.IsOwned(endpoint, 0));
        }
    }
    private static ProcessStartInfo TestChild(string arg)
    {
        // dotnet run uses the checks apphost. When hosted by dotnet directly, pass the assembly explicitly.
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Missing current executable.");
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) info.ArgumentList.Add(typeof(CoreChecks).Assembly.Location);
        info.ArgumentList.Add(arg); return info;
    }
    private static void ChildExit() => ChildExitAsync().GetAwaiter().GetResult();
    private static async Task ChildExitAsync()
    {
        var log = new LogBuffer(); await using var child = new OwnedProcess(TestChild("--child-exit"), log);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20)); Assert(await child.WaitAsync(timeout.Token) == 7);
        Assert(log.ReadAfter(0).Lines.Any(l => l.Contains("test stdout", StringComparison.Ordinal)) && log.ReadAfter(0).Lines.Any(l => l.Contains("test stderr", StringComparison.Ordinal)));
    }
    private static void ChildStop() => ChildStopAsync().GetAwaiter().GetResult();
    private static async Task ChildStopAsync()
    {
        var child = new OwnedProcess(TestChild("--child-wait"), new LogBuffer()); using var process = Process.GetProcessById(child.Id);
        _ = process.SafeHandle; // Retain a handle before the job terminates its child.
        await child.DisposeAsync(); Assert(process.WaitForExit(5000));
    }
    internal static void RealCore()
    {
        var executable = Environment.GetEnvironmentVariable("XRAY_TEST_CORE");
        if (string.IsNullOrWhiteSpace(executable)) { Console.WriteLine("SKIP: XRAY_TEST_CORE not supplied; real Xray acceptance pending."); return; }
        RealCore(executable);
    }
    internal static void RealCore(string executable)
    {
        // The supplied core was already verified by CI. Run it in place, leaving
        // its executable and assets outside the disposable configuration directory.
        // Windows can retain an executable image/AV handle after process exit.
        executable = Path.GetFullPath(executable);
        if (!Path.GetFileName(executable).Equals("xray.exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(executable))
            throw new FileNotFoundException("XRAY_TEST_CORE must point to an existing xray.exe.", executable);
        WithDirectory(root => RealCoreAsync(root, executable).GetAwaiter().GetResult());
    }
    private static async Task RealCoreAsync(string root, string executable)
    {
        var session = new SessionController(Path.GetDirectoryName(executable)!, Path.Combine(root, "data"));
        using var token = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        Console.WriteLine("Integration: core version and malformed configuration");
        await session.CheckAsync(token.Token); Assert(session.Version?.IsBaseline == true);
        var invalid = await session.ValidateAsync("{"u8.ToArray(), root, token.Token);
        Assert(invalid.ExitCode != 0 && !session.HasChild && CoreOutput.Cause(invalid.Output) is not null);
        Console.WriteLine("Integration: validate generated share-link configurations");
        foreach (var (name, link) in ConnectChecks.SampleLinks())
        {
            var generated = await session.ValidateAsync(ShareLink.Parse(link).Config, root, token.Token);
            if (generated.ExitCode != 0) throw new InvalidOperationException($"Xray rejected the generated '{name}' configuration: {string.Join(" | ", generated.Output)}");
        }
        Console.WriteLine("Integration: report why a busy port stops the core");
        using (var occupied = new TcpListener(IPAddress.Loopback, 0))
        {
            occupied.Start();
            var taken = new Inbound("busy", "http", IPAddress.Loopback, ((IPEndPoint)occupied.LocalEndpoint).Port, false);
            var busyConfig = ConfigUpgrade.AddLoopbackHttp("""{"outbounds":[{"protocol":"freedom"}]}"""u8.ToArray(), taken.Port);
            try { await session.StartAsync(busyConfig, root, taken, token.Token); throw new InvalidOperationException("A busy port was accepted."); }
            catch (InvalidOperationException ex) { Assert(ex.Message.Contains("Xray says: ", StringComparison.Ordinal) && !session.HasChild); }
        }
        int httpPort, socksPort;
        using var origin = new TcpListener(IPAddress.Loopback, 0);
        origin.Start();
        using (var http = new TcpListener(IPAddress.Loopback, 0))
        using (var socks = new TcpListener(IPAddress.Loopback, 0))
        {
            http.Start(); socks.Start();
            httpPort = ((IPEndPoint)http.LocalEndpoint).Port;
            socksPort = ((IPEndPoint)socks.LocalEndpoint).Port;
        }
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            inbounds = new[]
            {
                new { tag = "http-test", listen = "127.0.0.1", port = httpPort, protocol = "http" },
                new { tag = "socks-test", listen = "127.0.0.1", port = socksPort, protocol = "socks" }
            },
            outbounds = new[] { new { protocol = "freedom" } }
        });
        var endpoints = ConfigInspector.Inspect(bytes).Endpoints;
        var endpoint = endpoints.Single(e => e.Protocol == "http");
        try
        {
            Console.WriteLine("Integration: validate and start synthetic configuration");
            var result = await session.ValidateAsync(bytes, root, token.Token); Assert(result.ExitCode == 0);
            await session.StartAsync(bytes, root, endpoint, token.Token);
            Assert(session.State == CoreState.Running && session.Pid is int pid && TcpListeners.IsOwned(endpoint, pid));
            foreach (var proxy in endpoints)
            {
                Console.WriteLine($"Integration: verify {proxy.Protocol} traffic");
                Assert(TcpListeners.IsOwned(proxy, session.Pid!.Value));
                await VerifyLoopbackTrafficAsync(origin, proxy, token.Token);
            }
            Console.WriteLine("Integration: stop and restart owned core");
            await session.StopAsync(); Assert(session.State == CoreState.Stopped && !session.HasChild);
            // Restart the same snapshot inputs, then simulate an unexpected owned-core exit.
            await session.StartAsync(bytes, root, endpoint, token.Token);
            using var process = Process.GetProcessById(session.Pid!.Value);
            _ = process.SafeHandle;
            process.Kill();
            await process.WaitForExitAsync(token.Token);
            await session.PollAsync();
            Assert(session.State == CoreState.Faulted && !session.HasChild && session.LastExitCode is not null);
            await session.StartAsync(bytes, root, endpoint, token.Token);
            Assert(session.State == CoreState.Running && session.HasChild);
            await session.StopAsync(); Assert(!session.HasChild);
        }
        catch
        {
            // This fixture contains only generated loopback configuration, no private data.
            foreach (var line in session.Log.ReadAfter(0).Lines) Console.Error.WriteLine(line);
            throw;
        }
        finally { if (session.HasChild) await session.StopAsync(); }
    }

    private static async Task VerifyLoopbackTrafficAsync(TcpListener origin, Inbound proxy, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        var marker = Guid.NewGuid().ToString("N");
        var server = ServeOnceAsync(origin, marker, limit.Token);
        try
        {
            using var handler = NetworkProbes.CreateHandler(proxy);
            using var client = new HttpClient(handler);
            // Plain HTTP is intentional for this local fixture, with no remote DNS or public traffic.
            var response = await client.GetStringAsync(new Uri($"http://127.0.0.1:{((IPEndPoint)origin.LocalEndpoint).Port}/{marker}"), limit.Token);
            await server;
            Assert(response == marker);
        }
        finally
        {
            limit.Cancel();
            // Observe the server task even if the proxy request failed first.
            try { await server; } catch (OperationCanceledException) when (limit.IsCancellationRequested) { }
        }
    }

    private static async Task ServeOnceAsync(TcpListener listener, string marker, CancellationToken token)
    {
        using var connection = await listener.AcceptTcpClientAsync(token);
        await using var stream = connection.GetStream();
        var header = new byte[8192];
        var length = 0;
        while (length < header.Length)
        {
            var read = await stream.ReadAsync(header.AsMemory(length, 1), token);
            if (read == 0) throw new EndOfStreamException("Loopback request ended before its headers.");
            length += read;
            if (length >= 4 && header[length - 4] == 13 && header[length - 3] == 10 && header[length - 2] == 13 && header[length - 1] == 10) break;
        }
        var request = Encoding.ASCII.GetString(header, 0, length);
        Assert(request.StartsWith($"GET /{marker} HTTP/", StringComparison.Ordinal));
        Assert(request.EndsWith("\r\n\r\n", StringComparison.Ordinal));
        var body = Encoding.ASCII.GetBytes(marker);
        var responseHeader = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(responseHeader, token);
        await stream.WriteAsync(body, token);
    }
}
