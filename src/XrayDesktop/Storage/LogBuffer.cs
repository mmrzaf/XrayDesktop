namespace XrayDesktop.Storage;

// Session log kept in memory only, bounded in lines and characters.
internal sealed class LogBuffer
{
    internal const int MaxLines = 5000, MaxChars = 2 * 1024 * 1024;
    private const int MaxMessage = 4096;
    private readonly Lock sync = new();
    private readonly Queue<(long Id, string Source, string Text)> lines = new();
    private long sequence;
    private int chars;
    internal void Add(string source, string message)
    {
        var text = $"{DateTimeOffset.Now:HH:mm:ss} [{source}] {message[..Math.Min(message.Length, MaxMessage)]}";
        lock (sync)
        {
            lines.Enqueue((++sequence, source, text));
            // Account for CRLF in the displayed/exported Windows text as well.
            chars += text.Length + 2;
            while (lines.Count > MaxLines || chars > MaxChars) chars -= lines.Dequeue().Text.Length + 2;
        }
    }
    // Only the given sources, or all of them when none is named.
    internal (long Id, string[] Lines) ReadAfter(long id, params string[] sources)
    {
        lock (sync)
        {
            if (id >= sequence) return (sequence, []);
            return (sequence, lines.Where(l => l.Id > id && (sources.Length == 0 || sources.Contains(l.Source))).Select(l => l.Text).ToArray());
        }
    }
    internal void Clear() { lock (sync) { lines.Clear(); chars = 0; } }
}
