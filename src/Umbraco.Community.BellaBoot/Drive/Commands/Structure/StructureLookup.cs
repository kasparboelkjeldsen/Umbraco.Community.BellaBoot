using System.Text.Json.Nodes;
using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Drive.Commands.Structure;

/// <summary>One node from a Management API tree walk, with the "/"-joined names of its ancestor folders.</summary>
internal sealed record TreeEntry(JsonObject Item, string Id, string Name, bool IsFolder, string? FolderPath, string? ParentId);

/// <summary>
/// Shared helpers for the structure commands (doctype / datatype / template / schema):
/// tree walking, parallel fetching and alias/name/GUID → id resolution.
/// </summary>
internal static class StructureLookup
{
    private const int PageSize = 500;
    private const int Parallelism = 8;

    // ------------------------------------------------------------------ generic tree / fetch

    /// <summary>
    /// Walks "tree/{entity}/root" and "tree/{entity}/children?parentId=" recursively (paged).
    /// entity: "document-type", "data-type", "template", "media-type".
    /// </summary>
    public static async Task<List<TreeEntry>> WalkTreeAsync(UmbracoClient client, string entity, bool foldersOnly, CancellationToken ct)
    {
        var result = new List<TreeEntry>();
        await WalkLevelAsync(client, entity, null, null, foldersOnly, result, ct);
        return result;
    }

    private static async Task WalkLevelAsync(UmbracoClient client, string entity, string? parentId, string? folderPath,
        bool foldersOnly, List<TreeEntry> result, CancellationToken ct)
    {
        var items = await GetPagedAsync(client,
            parentId is null ? $"tree/{entity}/root" : $"tree/{entity}/children",
            new Dictionary<string, string?>
            {
                ["parentId"] = parentId,
                ["foldersOnly"] = foldersOnly ? "true" : null,
            }, ct);

        foreach (var node in items)
        {
            if (node is not JsonObject item) continue;
            var id = Str(item, "id") ?? "";
            var name = Str(item, "name") ?? "";
            var isFolder = item["isFolder"]?.GetValue<bool>() ?? false;
            result.Add(new TreeEntry(item, id, name, isFolder, folderPath, parentId));

            if (item["hasChildren"]?.GetValue<bool>() == true)
            {
                // only folders contribute to the folder path; nested items (e.g. child templates) keep the parent's path
                var childPath = isFolder ? (folderPath is null ? name : $"{folderPath}/{name}") : folderPath;
                await WalkLevelAsync(client, entity, id, childPath, foldersOnly, result, ct);
            }
        }
    }

    /// <summary>GET a paged {total, items} endpoint until all items are read.</summary>
    public static async Task<List<JsonNode?>> GetPagedAsync(UmbracoClient client, string path, IDictionary<string, string?>? query, CancellationToken ct)
    {
        var all = new List<JsonNode?>();
        var skip = 0;
        while (true)
        {
            var q = new Dictionary<string, string?>(query ?? new Dictionary<string, string?>())
            {
                ["skip"] = skip.ToString(),
                ["take"] = PageSize.ToString(),
            };
            var page = await client.GetAsync(path, q, ct);
            var items = page?["items"] as JsonArray;
            if (items is null || items.Count == 0) break;
            all.AddRange(items.Select(i => i?.DeepClone()));
            skip += items.Count;
            var total = page?["total"]?.GetValue<long>() ?? 0;
            if (skip >= total || items.Count < PageSize) break;
        }
        return all;
    }

    /// <summary>GET "{pathPrefix}/{id}" for every id, in parallel, preserving order.</summary>
    public static async Task<List<JsonObject>> FetchAllAsync(UmbracoClient client, string pathPrefix, IReadOnlyList<string> ids, CancellationToken ct)
    {
        var results = new JsonObject?[ids.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, ids.Count),
            new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = ct },
            async (i, token) => results[i] = await client.GetAsync($"{pathPrefix}/{ids[i]}", null, token) as JsonObject);
        return results.Where(r => r is not null).Select(r => r!).ToList();
    }

    // ------------------------------------------------------------------ document types

    /// <summary>All document types (full objects) paired with their folder path.</summary>
    public static async Task<List<(JsonObject DocType, string? Folder)>> ListDocTypesAsync(UmbracoClient client, CancellationToken ct)
    {
        var entries = (await WalkTreeAsync(client, "document-type", false, ct)).Where(e => !e.IsFolder).ToList();
        var full = await FetchAllAsync(client, "document-type", entries.Select(e => e.Id).ToList(), ct);
        var folderById = entries.ToDictionary(e => e.Id, e => e.FolderPath, StringComparer.OrdinalIgnoreCase);
        return full.Select(d => (d, folderById.GetValueOrDefault(Str(d, "id") ?? ""))).ToList();
    }

    /// <summary>Resolves alias / name / GUID to the full document type JSON (GET document-type/{id}).</summary>
    public static async Task<JsonObject> GetDocTypeAsync(UmbracoClient client, string aliasOrId, CancellationToken ct)
    {
        if (Inputs.IsGuid(aliasOrId))
            return await client.GetAsync($"document-type/{aliasOrId}", null, ct) as JsonObject
                   ?? throw new CliException(ExitCodes.NotFound, $"Document type '{aliasOrId}' not found.");

        // 1. cheap path: item search (matches name/alias substrings), then fetch candidates and compare alias
        try
        {
            var hits = await client.GetAsync("item/document-type/search",
                new Dictionary<string, string?> { ["query"] = aliasOrId, ["take"] = "50" }, ct);
            var ids = (hits?["items"] as JsonArray ?? [])
                .OfType<JsonObject>().Select(i => Str(i, "id")).Where(i => i is not null).Select(i => i!).ToList();
            if (ids.Count > 0)
            {
                var candidates = await FetchAllAsync(client, "document-type", ids, ct);
                var match = PickByAliasOrName(candidates, aliasOrId);
                if (match is not null) return match;
            }
        }
        catch (ApiException ex) when (ex.StatusCode is 404 or 400)
        {
            // older servers: fall through to the full walk
        }

        // 2. full walk
        var all = await ListDocTypesAsync(client, ct);
        var found = PickByAliasOrName(all.Select(a => a.DocType).ToList(), aliasOrId);
        if (found is not null) return found;

        throw NotFound("Document type", aliasOrId,
            all.SelectMany(a => new[] { Str(a.DocType, "alias"), Str(a.DocType, "name") }));
    }

    public static async Task<string> ResolveDocTypeIdAsync(UmbracoClient client, string aliasOrId, CancellationToken ct)
        => Inputs.IsGuid(aliasOrId) ? aliasOrId : Str(await GetDocTypeAsync(client, aliasOrId, ct), "id")!;

    /// <summary>Resolves a document type folder by GUID, name, or "Parent/Child" path.</summary>
    public static async Task<string> ResolveDocTypeFolderIdAsync(UmbracoClient client, string nameOrId, CancellationToken ct)
    {
        if (Inputs.IsGuid(nameOrId)) return nameOrId;
        var folders = (await WalkTreeAsync(client, "document-type", true, ct)).Where(e => e.IsFolder).ToList();
        var wanted = nameOrId.Trim('/');
        var match = folders.FirstOrDefault(f => string.Equals(FullPath(f), wanted, StringComparison.OrdinalIgnoreCase))
                    ?? folders.FirstOrDefault(f => string.Equals(f.Name, wanted, StringComparison.OrdinalIgnoreCase));
        if (match is not null) return match.Id;
        throw NotFound("Document type folder", nameOrId, folders.Select(FullPath));
    }

    public static string FullPath(TreeEntry e) => e.FolderPath is null ? e.Name : $"{e.FolderPath}/{e.Name}";

    // ------------------------------------------------------------------ data types

    /// <summary>All data types: {id, name, editorAlias, editorUiAlias, folder}.</summary>
    public static async Task<List<JsonObject>> ListDataTypesAsync(UmbracoClient client, CancellationToken ct)
    {
        var entries = (await WalkTreeAsync(client, "data-type", false, ct)).Where(e => !e.IsFolder).ToList();

        // filter/data-type gives editorAlias for everything in one (paged) call; fall back to per-item GETs.
        Dictionary<string, JsonObject> byId;
        try
        {
            var items = await GetPagedAsync(client, "filter/data-type", null, ct);
            byId = items.OfType<JsonObject>().Where(i => Str(i, "id") is not null)
                .GroupBy(i => Str(i, "id")!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        }
        catch (ApiException ex) when (ex.StatusCode is 404 or 400 or 405)
        {
            var full = await FetchAllAsync(client, "data-type", entries.Select(e => e.Id).ToList(), ct);
            byId = full.ToDictionary(f => Str(f, "id")!, f => f, StringComparer.OrdinalIgnoreCase);
        }

        return entries.Select(e =>
        {
            var info = byId.GetValueOrDefault(e.Id);
            var o = new JsonObject
            {
                ["id"] = e.Id,
                ["name"] = e.Name,
                ["editorAlias"] = info is null ? null : Str(info, "editorAlias"),
                ["editorUiAlias"] = Str(info ?? e.Item, "editorUiAlias") ?? Str(e.Item, "editorUiAlias"),
                ["folder"] = e.FolderPath,
            };
            return o;
        }).ToList();
    }

    /// <summary>Resolves a data type by GUID or name (case-insensitive).</summary>
    public static async Task<string> ResolveDataTypeIdAsync(UmbracoClient client, string nameOrId, CancellationToken ct)
    {
        if (Inputs.IsGuid(nameOrId)) return nameOrId;

        try
        {
            var hits = await client.GetAsync("filter/data-type",
                new Dictionary<string, string?> { ["name"] = nameOrId, ["take"] = "100" }, ct);
            var exact = (hits?["items"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(i => string.Equals(Str(i, "name"), nameOrId, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exact.Count > 0)
            {
                if (exact.Count > 1)
                    Output.Info($"Several data types are named '{nameOrId}'; using {Str(exact[0], "id")}. Pass a GUID to be explicit.");
                return Str(exact[0], "id")!;
            }
        }
        catch (ApiException ex) when (ex.StatusCode is 404 or 400 or 405)
        {
        }

        var entries = (await WalkTreeAsync(client, "data-type", false, ct)).Where(e => !e.IsFolder).ToList();
        var match = entries.FirstOrDefault(e => string.Equals(e.Name, nameOrId, StringComparison.OrdinalIgnoreCase));
        if (match is not null) return match.Id;
        throw NotFound("Data type", nameOrId, entries.Select(e => e.Name));
    }

    // ------------------------------------------------------------------ templates

    /// <summary>All templates (full objects from GET template/{id}).</summary>
    public static async Task<List<JsonObject>> ListTemplatesAsync(UmbracoClient client, CancellationToken ct)
    {
        var entries = await WalkTreeAsync(client, "template", false, ct);
        return await FetchAllAsync(client, "template", entries.Where(e => !e.IsFolder).Select(e => e.Id).ToList(), ct);
    }

    /// <summary>Resolves a template by GUID, alias or name.</summary>
    public static async Task<string> ResolveTemplateIdAsync(UmbracoClient client, string aliasOrId, CancellationToken ct)
        => Inputs.IsGuid(aliasOrId) ? aliasOrId : Str(await GetTemplateAsync(client, aliasOrId, ct), "id")!;

    public static async Task<JsonObject> GetTemplateAsync(UmbracoClient client, string aliasOrId, CancellationToken ct)
    {
        if (Inputs.IsGuid(aliasOrId))
            return await client.GetAsync($"template/{aliasOrId}", null, ct) as JsonObject
                   ?? throw new CliException(ExitCodes.NotFound, $"Template '{aliasOrId}' not found.");

        try
        {
            // item search returns alias directly
            var hits = await client.GetAsync("item/template/search",
                new Dictionary<string, string?> { ["query"] = aliasOrId, ["take"] = "50" }, ct);
            var items = (hits?["items"] as JsonArray ?? []).OfType<JsonObject>().ToList();
            var hit = PickByAliasOrName(items, aliasOrId);
            if (hit is not null)
                return await client.GetAsync($"template/{Str(hit, "id")}", null, ct) as JsonObject
                       ?? throw new CliException(ExitCodes.NotFound, $"Template '{aliasOrId}' not found.");
        }
        catch (ApiException ex) when (ex.StatusCode is 404 or 400 or 405)
        {
        }

        var all = await ListTemplatesAsync(client, ct);
        var match = PickByAliasOrName(all, aliasOrId);
        if (match is not null) return match;
        throw NotFound("Template", aliasOrId, all.SelectMany(t => new[] { Str(t, "alias"), Str(t, "name") }));
    }

    // ------------------------------------------------------------------ misc helpers

    /// <summary>Exact alias (case-sensitive), then alias (ignore case), then name (ignore case).</summary>
    public static JsonObject? PickByAliasOrName(IReadOnlyList<JsonObject> candidates, string input)
        => candidates.FirstOrDefault(c => Str(c, "alias") == input)
           ?? candidates.FirstOrDefault(c => string.Equals(Str(c, "alias"), input, StringComparison.OrdinalIgnoreCase))
           ?? candidates.FirstOrDefault(c => string.Equals(Str(c, "name"), input, StringComparison.OrdinalIgnoreCase));

    public static string? Str(JsonNode? node, string key)
    {
        try { return node?[key]?.GetValue<string>(); }
        catch (InvalidOperationException) { return node?[key]?.ToJsonString(); }
    }

    public static string NewId() => Guid.NewGuid().ToString();

    /// <summary>CliException(NotFound) listing up to 10 close matches from the given names.</summary>
    public static CliException NotFound(string what, string input, IEnumerable<string?> names)
    {
        var close = names.Where(n => !string.IsNullOrEmpty(n)).Select(n => n!).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(n => (n, score: Similarity(n, input)))
            .Where(x => x.score <= Math.Max(3, input.Length / 3) || x.n.Contains(input, StringComparison.OrdinalIgnoreCase)
                        || input.Contains(x.n, StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.score).Take(10).Select(x => (JsonNode?)x.n).ToArray();
        var msg = close.Length > 0
            ? $"{what} '{input}' not found. Did you mean: {string.Join(", ", close.Select(c => c!.GetValue<string>()))}?"
            : $"{what} '{input}' not found.";
        return new CliException(ExitCodes.NotFound, msg, close.Length > 0 ? new JsonObject { ["closeMatches"] = new JsonArray(close) } : null);
    }

    private static int Similarity(string a, string b)
    {
        a = a.ToLowerInvariant(); b = b.ToLowerInvariant();
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
        for (var j = 1; j <= b.Length; j++)
            d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return d[a.Length, b.Length];
    }

    /// <summary>Text option value: literal text, "@path" (file contents) or "-" (stdin). null stays null.</summary>
    public static string? ReadText(string? value)
    {
        if (value is null) return null;
        if (value == "-") return Console.In.ReadToEnd();
        if (value.StartsWith('@'))
        {
            var path = value[1..];
            if (!File.Exists(path)) throw new CliException(ExitCodes.Usage, $"File not found: {path}");
            return File.ReadAllText(path);
        }
        return value;
    }

    /// <summary>Splits "a,b, c" into trimmed non-empty parts.</summary>
    public static List<string> SplitList(string? value)
        => string.IsNullOrWhiteSpace(value) ? [] : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
