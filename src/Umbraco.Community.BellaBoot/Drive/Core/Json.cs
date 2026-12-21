using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Umbraco.Community.BellaBoot.Drive.Core;

/// <summary>
/// Shared System.Text.Json settings: camelCase, nulls omitted, non-ASCII left unescaped (Danish stays readable),
/// lenient reading (case-insensitive, comments, trailing commas).
/// </summary>
public static class JsonDefaults
{
    /// <summary>Single-line output. Use for request bodies and anything machine-to-machine.</summary>
    public static JsonSerializerOptions Options { get; } = Create(indented: false);

    /// <summary>Same as Options but indented.</summary>
    public static JsonSerializerOptions Indented { get; } = Create(indented: true);

    /// <summary>Options for printing: indented unless Output.Compact.</summary>
    public static JsonSerializerOptions ForOutput => Output.Compact ? Options : Indented;

    /// <summary>Reader options for JsonNode.Parse (comments and trailing commas allowed).</summary>
    public static JsonDocumentOptions DocumentOptions { get; } = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    private static JsonSerializerOptions Create(bool indented) => new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = indented,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        NumberHandling = JsonNumberHandling.Strict,
        // explicit so it also works where reflection is off by default (file-based apps, trimming-aware hosts)
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };
}
