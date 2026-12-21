using System.Text.Json;
using System.Text.Json.Nodes;
using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Drive.Commands.Content;

/// <summary>
/// Builds the Management API "values" array ([{alias, culture, segment, value}]) from either
/// a friendly map {"title":"Hi"} or the raw API array, and merges updates into existing values.
/// </summary>
internal static class ContentValues
{
    /// <summary>
    /// input: null -> empty array. JsonArray -> raw API values (passed through, culture/segment defaulted to null).
    /// JsonObject -> friendly map: aliases checked against the type's properties (incl. compositions);
    /// culture applied only to culture-variant properties. Unknown alias -> CliException(Usage) listing valid aliases.
    /// </summary>
    public static async Task<JsonArray> BuildAsync(JsonNode? input, IReadOnlyList<PropertyDef> props, string? culture,
        string typeAlias, ContentLookups lookups, CancellationToken ct)
    {
        var result = new JsonArray();
        switch (input)
        {
            case null:
                return result;

            case JsonArray raw:
                foreach (var entry in raw)
                {
                    if (entry is not JsonObject o || J.Str(o["alias"]) is null)
                        throw new CliException(ExitCodes.Usage,
                            "--values array entries must be objects like {\"alias\":\"title\",\"culture\":null,\"segment\":null,\"value\":\"Hi\"}.");
                    var clone = (JsonObject)o.DeepClone();
                    clone.Remove("editorAlias");
                    if (!clone.ContainsKey("culture")) clone["culture"] = null;
                    if (!clone.ContainsKey("segment")) clone["segment"] = null;
                    result.Add(clone);
                }
                return result;

            case JsonObject map:
                var unknown = new List<string>();
                foreach (var (key, value) in map)
                {
                    var def = props.FirstOrDefault(p => string.Equals(p.Alias, key, StringComparison.OrdinalIgnoreCase));
                    if (def is null) { unknown.Add(key); continue; }
                    if (def.VariesByCulture && culture is null)
                        throw new CliException(ExitCodes.Usage, $"Property '{def.Alias}' varies by culture; pass --culture <iso>.");
                    result.Add(new JsonObject
                    {
                        ["alias"] = def.Alias,
                        ["culture"] = def.VariesByCulture ? culture : null,
                        ["segment"] = null,
                        ["value"] = await ConvertAsync(def, value?.DeepClone(), lookups, ct),
                    });
                }
                if (unknown.Count > 0)
                {
                    var valid = props.Select(p => p.Alias).OrderBy(a => a, StringComparer.OrdinalIgnoreCase).ToList();
                    throw new CliException(ExitCodes.Usage,
                        $"Unknown property alias(es) for '{typeAlias}': {string.Join(", ", unknown)}. Valid aliases: {string.Join(", ", valid)}",
                        new JsonObject
                        {
                            ["unknown"] = new JsonArray(unknown.Select(u => (JsonNode?)u).ToArray()),
                            ["validAliases"] = new JsonArray(props.Select(p => (JsonNode?)new JsonObject
                            {
                                ["alias"] = p.Alias,
                                ["name"] = p.Name,
                                ["variesByCulture"] = p.VariesByCulture,
                            }).ToArray()),
                        });
                }
                return result;

            default:
                throw new CliException(ExitCodes.Usage,
                    "--values must be a JSON object ({\"alias\": value}) or the raw API array ([{\"alias\",\"culture\",\"segment\",\"value\"}]).");
        }
    }

    /// <summary>
    /// Friendly conveniences for common editors when the caller passes a plain string:
    /// RichText -> {markup, blocks:null}; MediaPicker3 -> [{key, mediaKey}] from GUID(s); Tags -> string array.
    /// Anything else is passed through unchanged.
    /// </summary>
    private static async Task<JsonNode?> ConvertAsync(PropertyDef def, JsonNode? value, ContentLookups lookups, CancellationToken ct)
    {
        if (value is null) return null;
        var kind = value.GetValueKind();
        var isString = kind == JsonValueKind.String;
        var isStringArray = value is JsonArray arr && arr.All(x => x?.GetValueKind() == JsonValueKind.String);
        if (!isString && !isStringArray) return value;

        var editor = await lookups.EditorAliasAsync(def.DataTypeId, ct);
        switch (editor)
        {
            case "Umbraco.RichText" or "Umbraco.TinyMCE" when isString:
                return new JsonObject { ["markup"] = value.GetValue<string>(), ["blocks"] = null };

            case "Umbraco.MediaPicker3":
                var ids = isString
                    ? value.GetValue<string>().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    : ((JsonArray)value).Select(x => x!.GetValue<string>()).ToArray();
                if (ids.Length == 0 || !ids.All(Inputs.IsGuid)) return value;
                return new JsonArray(ids.Select(id => (JsonNode?)new JsonObject
                {
                    ["key"] = Guid.NewGuid().ToString(),
                    ["mediaKey"] = id,
                }).ToArray());

            case "Umbraco.Tags" when isString:
                return new JsonArray(value.GetValue<string>()
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(t => (JsonNode?)t).ToArray());

            default:
                return value;
        }
    }

    /// <summary>Existing values (response model) -> request model: strips editorAlias, keeps alias/culture/segment/value.</summary>
    public static JsonArray ToRequest(JsonNode? existing) =>
        new(J.Objects(existing).Select(v => (JsonNode?)new JsonObject
        {
            ["alias"] = J.Str(v["alias"]),
            ["culture"] = J.Str(v["culture"]),
            ["segment"] = J.Str(v["segment"]),
            ["value"] = v["value"]?.DeepClone(),
        }).ToArray());

    /// <summary>Merge updates into existing values by alias + culture + segment (updates win, new ones appended).</summary>
    public static JsonArray Merge(JsonNode? existing, JsonArray updates)
    {
        var merged = ToRequest(existing);
        foreach (var update in updates.OfType<JsonObject>())
        {
            var alias = J.Str(update["alias"]);
            var match = merged.OfType<JsonObject>().FirstOrDefault(m =>
                string.Equals(J.Str(m["alias"]), alias, StringComparison.OrdinalIgnoreCase)
                && J.SameCulture(J.Str(m["culture"]), J.Str(update["culture"]))
                && J.SameCulture(J.Str(m["segment"]), J.Str(update["segment"])));
            if (match is not null) match["value"] = update["value"]?.DeepClone();
            else merged.Add(update.DeepClone());
        }
        return merged;
    }
}
