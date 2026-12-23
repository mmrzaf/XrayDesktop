using System.Text;

namespace XrayDesktop.Config;

// Configuration bytes as text for a Windows text box, which breaks lines only on
// CRLF although most configurations use LF. The BOM and the line ending of the
// file survive an edit, and unedited text gives back the exact original bytes.
internal sealed class EditableConfig
{
    private readonly byte[] original;
    private readonly bool bom, crlf;
    internal string Text { get; }

    internal EditableConfig(byte[] bytes)
    {
        original = bytes;
        bom = ConfigJson.HasBom(bytes);
        string text;
        try { text = new UTF8Encoding(false, true).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0)); }
        catch (DecoderFallbackException ex) { throw new InvalidDataException("This file is not UTF-8 text, so it cannot be edited here.", ex); }
        crlf = text.Contains("\r\n", StringComparison.Ordinal);
        Text = ToWindows(text);
    }

    internal byte[] ToBytes(string edited)
    {
        edited = ToWindows(edited);
        if (edited == Text) return original;
        var bytes = Encoding.UTF8.GetBytes(crlf ? edited : edited.Replace("\r\n", "\n", StringComparison.Ordinal));
        if (bom) bytes = ConfigJson.WithBom(bytes);
        if (bytes.Length > ProfileStore.MaxConfigBytes) throw new InvalidDataException("Configuration exceeds 10 MiB.");
        return bytes;
    }

    private static string ToWindows(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal);
}
