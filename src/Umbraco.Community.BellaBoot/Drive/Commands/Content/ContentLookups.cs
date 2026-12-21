using System.Text.Json.Nodes;
using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Drive.Commands.Content;

/// <summary>A property on a document/media type (own or inherited from a composition) with effective variance.</summary>
internal sealed record PropertyDef(string Alias, string Name, string? DataTypeId, bool VariesByCulture, bool VariesBySegment);

/// <summary>Small JSON helpers shared by the content/media commands.</summary>
internal static class J
{
    public static string? Str(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) ? s : node is null ? null : node.GetValueKind() == System.Text.Json.JsonValueKind.Null ? null : node.ToString();

    public static bool Bool(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    public static IEnumerable<JsonObject> Objects(JsonNode? node) =>
        node is JsonArray a ? a.OfType<JsonObject>() : [];

    public static JsonObject? RefId(string? id) => id is null ? null : new JsonObject { ["id"] = id };

    public static bool SameCulture(string? a, string? b) =>
        string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Per-invocation lookups with caching: document types, media types, templates (by alias or id),
/// data type editor aliases, composition-aware property lists, and the default language.
/// </summary>
internal sealed class ContentLookups(UmbracoClient client)
{
    private readonly Dictionary<string, JsonObject> _byId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, JsonObject>> _walked = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _editorAliases = new(StringComparer.OrdinalIgnoreCase);
    private string? _defaultCulture;

    public UmbracoClient Client => client;

    /// <summary>GET {kind}/{id} (kind = "document-type" | "media-type" | "template" | "data-type"), cached.</summary>
    public async Task<JsonObject> GetByIdAsync(string kind, string id, CancellationToken ct)
    {
        var key = kind + ":" + id;
        if (_byId.TryGetValue(key, out var cached)) return cached;
        var node = await client.GetAsync($"{kind}/{id}", ct: ct) as JsonObject
            ?? throw new CliException(ExitCodes.ApiError, $"Empty response from {kind}/{id}");
        _byId[key] = node;
        return node;
    }

    /// <summary>Alias of a type by id, or null when it can't be read (e.g. no permission).</summary>
    public async Task<string?> AliasOfAsync(string kind, string? id, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(id)) return null;
        try { return J.Str((await GetByIdAsync(kind, id, ct))["alias"]); }
        catch (CliException) { return null; }
    }

    /// <summary>Resolve a type by GUID or alias (case-insensitive); NotFound lists known aliases.</summary>
    public async Task<JsonObject> ResolveAsync(string kind, string aliasOrId, CancellationToken ct)
    {
        if (Inputs.IsGuid(aliasOrId)) return await GetByIdAsync(kind, aliasOrId, ct);
        var found = await FindByAliasAsync(kind, aliasOrId, ct);
        if (found is not null) return found;
        var all = await WalkAllAsync(kind, ct);
        var aliases = new JsonArray(all.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).Select(k => (JsonNode?)k).ToArray());
        throw new CliException(ExitCodes.NotFound, $"No {kind} with alias '{aliasOrId}'.",
            new JsonObject { ["alias"] = aliasOrId, ["available"] = aliases });
    }

    /// <summary>Find a type by alias: item/{kind}/search first, then a full tree walk. Null when missing.</summary>
    public async Task<JsonObject?> FindByAliasAsync(string kind, string alias, CancellationToken ct)
    {
        if (_walked.TryGetValue(kind, out var known))
            return known.TryGetValue(alias, out var hit) ? hit : null;

        try
        {
            var search = await client.GetAsync($"item/{kind}/search",
                new Dictionary<string, string?> { ["query"] = alias, ["skip"] = "0", ["take"] = "50" }, ct);
            var items = search is JsonObject so ? so["items"] : search;
            foreach (var item in J.Objects(items))
            {
                var id = J.Str(item["id"]);
                if (id is null) continue;
                var full = await GetByIdAsync(kind, id, ct);
                if (string.Equals(J.Str(full["alias"]), alias, StringComparison.OrdinalIgnoreCase)) return full;
            }
        }
        catch (ApiException) { /* search endpoint missing / not permitted: fall back to the tree walk */ }

        var all = await WalkAllAsync(kind, ct);
        return all.TryGetValue(alias, out var found) ? found : null;
    }

    /// <summary>Every type of a kind keyed by alias, via tree/{kind}/root + children (folders recursed).</summary>
    private async Task<Dictionary<string, JsonObject>> WalkAllAsync(string kind, CancellationToken ct)
    {
        if (_walked.TryGetValue(kind, out var done)) return done;
        var result = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string?>();
        queue.Enqueue(null);
        var guard = 0;
        while (queue.Count > 0 && guard++ < 500)
        {
            var parent = queue.Dequeue();
            var skip = 0;
            while (true)
            {
                var query = new Dictionary<string, string?> { ["skip"] = skip.ToString(), ["take"] = "500", ["foldersOnly"] = "false" };
                if (parent is not null) query["parentId"] = parent;
                var page = await client.GetAsync(parent is null ? $"tree/{kind}/root" : $"tree/{kind}/children", query, ct);
                var items = J.Objects(page?["items"]).ToList();
                foreach (var item in items)
                {
                    var id = J.Str(item["id"]);
                    if (id is null) continue;
                    if (!J.Bool(item["isFolder"]))
                    {
                        var full = await GetByIdAsync(kind, id, ct);
                        var a = J.Str(full["alias"]);
                        if (a is not null) result.TryAdd(a, full);
                    }
                    if (J.Bool(item["hasChildren"])) queue.Enqueue(id);
                }
                var total = (int?)page?["total"] ?? items.Count;
                skip += items.Count;
                if (items.Count == 0 || skip >= total) break;
            }
        }
        _walked[kind] = result;
        return result;
    }

    /// <summary>
    /// All properties of a document/media type including compositions (first definition wins).
    /// Effective variance = property flag AND the root type's flag (as Umbraco enforces).
    /// </summary>
    public async Task<List<PropertyDef>> PropertiesAsync(string kind, JsonObject type, CancellationToken ct)
    {
        var rootCulture = J.Bool(type["variesByCulture"]);
        var rootSegment = J.Bool(type["variesBySegment"]);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var props = new List<PropertyDef>();

        async Task Visit(JsonObject t)
        {
            var id = J.Str(t["id"]);
            if (id is not null && !visited.Add(id)) return;
            foreach (var p in J.Objects(t["properties"]))
            {
                var alias = J.Str(p["alias"]);
                if (alias is null || props.Any(x => string.Equals(x.Alias, alias, StringComparison.OrdinalIgnoreCase))) continue;
                props.Add(new PropertyDef(alias, J.Str(p["name"]) ?? alias, J.Str(p["dataType"]?["id"]),
                    J.Bool(p["variesByCulture"]) && rootCulture, J.Bool(p["variesBySegment"]) && rootSegment));
            }
            foreach (var comp in J.Objects(t["compositions"]))
            {
                var compId = J.Str((comp["documentType"] ?? comp["mediaType"] ?? comp["memberType"])?["id"]);
                if (compId is null || visited.Contains(compId)) continue;
                await Visit(await GetByIdAsync(kind, compId, ct));
            }
        }

        await Visit(type);
        return props;
    }

    /// <summary>Property editor alias of a data type (e.g. Umbraco.RichText), cached; null if unreadable.</summary>
    public async Task<string?> EditorAliasAsync(string? dataTypeId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(dataTypeId)) return null;
        if (_editorAliases.TryGetValue(dataTypeId, out var cached)) return cached;
        string? alias;
        try { alias = J.Str((await GetByIdAsync("data-type", dataTypeId, ct))["editorAlias"]); }
        catch (CliException) { alias = null; }
        _editorAliases[dataTypeId] = alias;
        return alias;
    }

    /// <summary>ISO code of the site's default language (item/language/default).</summary>
    public async Task<string> DefaultCultureAsync(CancellationToken ct)
    {
        if (_defaultCulture is not null) return _defaultCulture;
        var lang = await client.GetAsync("item/language/default", ct: ct);
        _defaultCulture = J.Str(lang?["isoCode"])
            ?? throw new CliException(ExitCodes.Usage, "Could not determine the default language; pass --culture <iso>.");
        return _defaultCulture;
    }
}
