using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;

namespace XrayDesktop.Config;

// The one way configuration bytes are read: UTF-8 with an optional BOM, comments
// and trailing commas allowed, as Xray accepts them. Everything else is reported
// as a JsonException, so callers have a single failure to handle.
internal static class ConfigJson
{
    private static readonly byte[] Bom = [0xef, 0xbb, 0xbf];
    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal static bool HasBom(byte[] bytes) => bytes.AsSpan().StartsWith(Bom);
    internal static byte[] WithBom(byte[] bytes) => [.. Bom, .. bytes];

    internal static JsonDocument Parse(byte[] bytes) => JsonDocument.Parse(Content(bytes), Lenient);
    internal static JsonNode? ParseNode(byte[] bytes) => JsonNode.Parse(Content(bytes).Span, null, Lenient);

    // Keeps names in any language readable instead of escaping them.
    internal static string Format(JsonNode node) => node.ToJsonString(Readable);
    internal static byte[] Serialize(JsonNode node) => Encoding.UTF8.GetBytes(Format(node));

    private static ReadOnlyMemory<byte> Content(byte[] bytes)
    {
        ReadOnlyMemory<byte> content = bytes.AsMemory(HasBom(bytes) ? Bom.Length : 0);
        return Utf8.IsValid(content.Span) ? content : throw new JsonException("The file is not UTF-8 text.");
    }
}
