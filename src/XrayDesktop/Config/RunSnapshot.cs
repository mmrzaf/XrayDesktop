using System.Security.Cryptography;
using XrayDesktop.Storage;

namespace XrayDesktop.Config;

// The exact bytes Xray validates and runs, in a private folder of their own.
internal sealed class RunSnapshot : IDisposable
{
    private readonly string directory;
    private readonly string hash;
    internal string Path { get; }
    internal string WorkingDirectory { get; }
    internal Inspection Inspection { get; }

    internal RunSnapshot(string dataDirectory, byte[] bytes, string workingDirectory)
    {
        WorkingDirectory = System.IO.Path.GetFullPath(workingDirectory);
        if (!Directory.Exists(WorkingDirectory)) throw new DirectoryNotFoundException("Profile working directory does not exist.");
        if (bytes.Length > ProfileStore.MaxConfigBytes) throw new InvalidDataException("Configuration exceeds 10 MiB.");
        directory = System.IO.Path.Combine(Root(dataDirectory), Guid.NewGuid().ToString("N"));
        Path = System.IO.Path.Combine(directory, "config.json");
        hash = Hash(bytes);
        Inspection = ConfigInspector.Inspect(bytes);
        AtomicFile.Write(Path, bytes);
    }

    internal void Verify() { if (hash != Hash(ProfileStore.ReadConfig(Path))) throw new InvalidDataException("Runtime snapshot changed after validation."); }

    // Snapshots hold server credentials, so none may outlive its run. A file that
    // is briefly locked (antivirus) must not turn a finished run into a failure:
    // the next start removes it.
    public void Dispose() => TryDelete(directory);

    // Call only while holding the single-instance lock and before starting Xray:
    // every snapshot found then was left by a run that crashed.
    internal static int RemoveStale(string dataDirectory)
    {
        var root = Root(dataDirectory);
        if (!Directory.Exists(root)) return 0;
        return Directory.GetDirectories(root)
            .Count(path => Guid.TryParseExact(System.IO.Path.GetFileName(path), "N", out _) && TryDelete(path));
    }

    private static string Root(string dataDirectory) => System.IO.Path.Combine(dataDirectory, "runtime");
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static bool TryDelete(string path)
    {
        try { Directory.Delete(path, recursive: true); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
