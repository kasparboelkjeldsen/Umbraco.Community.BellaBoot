using System.Text.Json.Nodes;
using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Drive.Commands.Content;

/// <summary>
/// Walks the document or media tree (tree/{kind}/root, tree/{kind}/children) and resolves
/// a reference that is either a GUID or a name path like "WWW/About us" (case-insensitive,
/// matched against any variant name, first match per segment).
/// </summary>
internal sealed class ContentTree(UmbracoClient client, string kind)
{
    /// <summary>"document" or "media".</summary>
    public string Kind => kind;

    public static bool IsRootRef(string? reference) =>
        reference is not null && (reference.Trim() is "/" || reference.Trim().Equals("root", StringComparison.OrdinalIgnoreCase));

    /// <summary>One page of children (parentId null = root).</summary>
    public async Task<(List<JsonObject> Items, int Total)> PageAsync(string? parentId, int skip, int take, CancellationToken ct)
    {
        var query = new Dictionary<string, string?> { ["skip"] = skip.ToString(), ["take"] = take.ToString() };
        if (parentId is not null) query["parentId"] = parentId;
        var page = await client.GetAsync(parentId is null ? $"tree/{kind}/root" : $"tree/{kind}/children", query, ct);
        var items = J.Objects(page?["items"]).ToList();
        var total = (int?)page?["total"] ?? items.Count;
        return (items, total);
    }

    /// <summary>All children (paged through).</summary>
    public async Task<List<JsonObject>> AllChildrenAsync(string? parentId, CancellationToken ct)
    {
        var all = new List<JsonObject>();
        while (true)
        {
            var (items, total) = await PageAsync(parentId, all.Count, 500, ct);
            all.AddRange(items);
            if (items.Count == 0 || all.Count >= total) return all;
        }
    }

    /// <summary>GUID -> itself. Name path -> id, or CliException(NotFound) listing the siblings at the failing level.</summary>
    public async Task<string> ResolveIdAsync(string reference, CancellationToken ct)
    {
        var trimmed = reference.Trim();
        if (Inputs.IsGuid(trimmed)) return trimmed;

        var segments = trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Length == 0)
            throw new CliException(ExitCodes.Usage, $"Empty {kind} reference. Use a GUID or a name path like \"WWW/About us\".");

        string? parentId = null;
        var walked = new List<string>();
        foreach (var segment in segments)
        {
            var children = await AllChildrenAsync(parentId, ct);
            var match = children.FirstOrDefault(c => NamesOf(c).Any(n => string.Equals(n, segment, StringComparison.OrdinalIgnoreCase)));
            if (match is null)
            {
                var under = walked.Count == 0 ? "(root)" : string.Join("/", walked);
                var siblings = children.Select(c => NameOf(c, null)).Where(n => n is not null).Distinct().ToList();
                throw new CliException(ExitCodes.NotFound,
                    $"No {kind} named '{segment}' under {under}. Siblings: {(siblings.Count == 0 ? "(none)" : string.Join(", ", siblings))}",
                    new JsonObject
                    {
                        ["path"] = reference,
                        ["segment"] = segment,
                        ["under"] = under,
                        ["siblings"] = new JsonArray(siblings.Select(s => (JsonNode?)s).ToArray()),
                    });
            }
            parentId = J.Str(match["id"]);
            walked.Add(NameOf(match, null) ?? segment);
        }
        return parentId!;
    }

    /// <summary>Optional parent reference: null/"root"/"/" -> null, else resolved id.</summary>
    public async Task<string?> ResolveParentAsync(string? reference, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(reference) || IsRootRef(reference) ? null : await ResolveIdAsync(reference, ct);

    public static IEnumerable<string> NamesOf(JsonObject item)
    {
        foreach (var v in J.Objects(item["variants"]))
            if (J.Str(v["name"]) is { } n) yield return n;
        if (J.Str(item["name"]) is { } direct) yield return direct;
    }

    /// <summary>Name for a culture (falls back to invariant / first variant).</summary>
    public static string? NameOf(JsonObject item, string? culture)
    {
        var variants = J.Objects(item["variants"]).ToList();
        if (culture is not null && variants.FirstOrDefault(v => J.SameCulture(J.Str(v["culture"]), culture)) is { } hit)
            return J.Str(hit["name"]);
        return variants.Select(v => J.Str(v["name"])).FirstOrDefault(n => n is not null) ?? J.Str(item["name"]);
    }

    public static bool IsPublishedState(string? state) =>
        state is "Published" or "PublishedPendingChanges";

    /// <summary>Compact summary of a document tree/item/search entry.</summary>
    public static async Task<JsonObject> SummarizeDocumentAsync(JsonObject item, ContentLookups lookups, string? culture, CancellationToken ct)
    {
        var variants = J.Objects(item["variants"]).ToList();
        var relevant = culture is null ? variants : variants.Where(v => J.Str(v["culture"]) is null || J.SameCulture(J.Str(v["culture"]), culture)).ToList();
        var summary = new JsonObject
        {
            ["id"] = J.Str(item["id"]),
            ["name"] = NameOf(item, culture),
            ["documentType"] = await lookups.AliasOfAsync("document-type", J.Str(item["documentType"]?["id"]), ct) ?? J.Str(item["documentType"]?["id"]),
            ["published"] = relevant.Any(v => IsPublishedState(J.Str(v["state"]))),
            ["hasChildren"] = J.Bool(item["hasChildren"]),
        };
        if (variants.Count > 1 || variants.Any(v => J.Str(v["culture"]) is not null))
        {
            summary["cultures"] = new JsonArray(variants.Select(v => (JsonNode?)new JsonObject
            {
                ["culture"] = J.Str(v["culture"]),
                ["name"] = J.Str(v["name"]),
                ["state"] = J.Str(v["state"]),
            }).ToArray());
        }
        return summary;
    }

    /// <summary>Compact summary of a media tree/item entry.</summary>
    public static async Task<JsonObject> SummarizeMediaAsync(JsonObject item, ContentLookups lookups, CancellationToken ct)
    {
        var summary = new JsonObject
        {
            ["id"] = J.Str(item["id"]),
            ["name"] = NameOf(item, null),
            ["mediaType"] = await lookups.AliasOfAsync("media-type", J.Str(item["mediaType"]?["id"]), ct) ?? J.Str(item["mediaType"]?["id"]),
            ["hasChildren"] = J.Bool(item["hasChildren"]),
        };
        if (J.Str(item["extension"]) is { } ext) summary["extension"] = ext;
        return summary;
    }
}
