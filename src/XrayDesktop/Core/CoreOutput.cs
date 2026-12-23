using System.Text.RegularExpressions;

namespace XrayDesktop.Core;

// Reduces what Xray printed to the one cause a person can act on.
internal static partial class CoreOutput
{
    // Xray ends every failed start or validation with this line; a crash of the
    // Go runtime prints "panic:" or "fatal error:" before its stack trace.
    private static readonly string[] Markers = ["Failed to start: ", "panic: ", "fatal error: "];

    // Null when Xray gave no reason. Accepts raw output and log-buffer lines.
    internal static string? Cause(IEnumerable<string> output)
    {
        foreach (var line in output.Reverse())
            foreach (var marker in Markers)
                if (line.IndexOf(marker, StringComparison.Ordinal) is >= 0 and var start)
                    return Innermost(line[(start + marker.Length)..].Trim());
        return null;
    }

    // Errors arrive as "outer > ... > inner". The last part says what is wrong,
    // unless it is only a word such as "EOF", which needs the part before it.
    private static string Innermost(string chain)
    {
        var parts = chain.Split(" > ").Select(part => PackageName().Replace(part, "")).ToArray();
        return parts.Length > 1 && !parts[^1].Contains(' ') ? $"{parts[^2]} ({parts[^1]})" : parts[^1];
    }

    // The Go package in front of a message, such as "infra/conf/serial: ".
    [GeneratedRegex(@"^\w+(/\w+)+: ", RegexOptions.CultureInvariant)]
    private static partial Regex PackageName();
}
