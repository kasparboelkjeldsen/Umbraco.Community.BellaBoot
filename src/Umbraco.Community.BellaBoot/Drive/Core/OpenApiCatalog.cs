using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Umbraco.Community.BellaBoot.Drive.Core;

public sealed record OperationParameter(string Name, string In, bool Required, string? Type, string? Description);

public sealed record OperationInfo(
    string OperationId,
    string Method,            // upper-case: GET, POST, PUT, DELETE, PATCH
    string Path,              // as in the spec, e.g. /umbraco/management/api/v1/document/{id}
    IReadOnlyList<string> Tags,
    string? Summary,
    IReadOnlyList<OperationParameter> Parameters,
    bool HasBody,
    string? BodyContentType);

/// <summary>
/// The Umbraco Management API OpenAPI document, used for discovery (`ops`) and for `call`.
/// Owned by part "core-openapi".
/// </summary>
public sealed class OpenApiCatalog
{
    private const string ManagementPrefix = "/umbraco/management/api/v1";
    private static readonly string[] SpecPaths =
    [
        "/umbraco/openapi/management.json",            // v17+
        "/umbraco/swagger/management/swagger.json",    // v14-16
    ];
    private static readonly string[] HttpMethods = ["get", "put", "post", "delete", "patch", "head", "options", "trace"];
    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(24);
    private const string EmbeddedSuffix = "Templates.Drive.openapi.management.json";

    private readonly JsonNode _document;
    private readonly List<OperationInfo> _operations = [];
    private readonly Dictionary<string, (JsonObject Op, JsonObject PathItem)> _raw = new(StringComparer.Ordinal);

    private OpenApiCatalog(JsonNode document)
    {
        _document = document;
        if (document["paths"] is not JsonObject paths) return;

        foreach (var (path, pathNode) in paths)
        {
            if (pathNode is not JsonObject pathItem) continue;
            foreach (var m in HttpMethods)
            {
                if (pathItem[m] is not JsonObject op) continue;
                var method = m.ToUpperInvariant();
                var opId = (op["operationId"] as JsonValue)?.ToString() ?? $"{method} {path}";
                var tags = (op["tags"] as JsonArray)?.Select(t => t?.ToString()).OfType<string>().ToList() ?? [];
                var summary = Str(op["summary"]) ?? Str(op["description"]);

                var body = op["requestBody"] is JsonObject rb ? Deref(rb) as JsonObject : null;
                string? bodyContentType = null;
                if (body?["content"] is JsonObject content)
                    bodyContentType = PickContentType(content);

                var info = new OperationInfo(opId, method, path, tags, summary,
                    MergeParameters(pathItem["parameters"] as JsonArray, op["parameters"] as JsonArray),
                    body is not null, bodyContentType);
                _operations.Add(info);
                _raw[Key(info)] = (op, pathItem);
            }
        }
    }

    /// <summary>
    /// Fetch the spec (tries /umbraco/openapi/management.json (v17+), then
    /// /umbraco/swagger/management/swagger.json (v14-16)), cache it on disk under
    /// {ProfileStore.ConfigDir}/cache/&lt;sha1(baseUrl)&gt;/management.json for 24h (refresh=true forces).
    /// If both URLs fail (swagger disabled in production), fall back to an embedded snapshot and
    /// say so via Output.Info.
    /// Order: fresh cache (mtime &lt; 24h, unless refresh) → live fetch (written to cache) →
    /// stale cache (any age) → embedded snapshot (Umbraco release-19.0.0 OpenApi.json).
    /// A response only counts as a spec when it parses as JSON with a "paths" object
    /// (sites may answer unknown routes with an HTML 200).
    /// </summary>
    public static async Task<OpenApiCatalog> LoadAsync(UmbracoClient client, bool refresh = false, CancellationToken ct = default)
    {
        var baseUrl = client.Settings.BaseUrl.TrimEnd('/');
        string? cacheFile = null;
        try
        {
            var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(baseUrl.ToLowerInvariant()))).ToLowerInvariant();
            cacheFile = Path.Combine(ProfileStore.ConfigDir, "cache", hash, "management.json");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // No usable config dir: run without a disk cache.
        }

        if (!refresh && cacheFile is not null && File.Exists(cacheFile)
            && DateTime.UtcNow - File.GetLastWriteTimeUtc(cacheFile) < CacheTtl
            && TryParseSpec(TryReadFile(cacheFile)) is { } fresh)
            return new OpenApiCatalog(fresh);

        var failures = new List<string>();
        foreach (var specPath in SpecPaths)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var bytes = await client.GetBytesAsync(specPath, ct).ConfigureAwait(false);
                if (TryParseSpec(bytes) is { } doc)
                {
                    if (cacheFile is not null) TryWriteCache(cacheFile, bytes);
                    return new OpenApiCatalog(doc);
                }
                failures.Add($"{specPath}: not an OpenAPI document");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failures.Add($"{specPath}: {(ex is ApiException api ? $"HTTP {api.StatusCode}" : ex.Message)}");
            }
        }

        var reason = string.Join("; ", failures);
        if (cacheFile is not null && File.Exists(cacheFile) && TryParseSpec(TryReadFile(cacheFile)) is { } stale)
        {
            Output.Info($"Could not fetch the OpenAPI spec from {baseUrl} ({reason}); using the cached copy from {File.GetLastWriteTimeUtc(cacheFile):u}.");
            return new OpenApiCatalog(stale);
        }

        var embedded = LoadEmbedded()
            ?? throw new CliException(ExitCodes.ApiError,
                $"Could not fetch the OpenAPI spec from {baseUrl} ({reason}) and no embedded fallback is available.");
        Output.Info($"Could not fetch the OpenAPI spec from {baseUrl} ({reason}); using the embedded snapshot (Umbraco 19.0.0). Operations may differ from this site's version.");
        return new OpenApiCatalog(embedded);
    }

    /// <summary>Build from an already-parsed OpenAPI document (used by tests).</summary>
    public static OpenApiCatalog FromDocument(JsonNode document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return new OpenApiCatalog(document);
    }

    public IReadOnlyList<OperationInfo> Operations => _operations;

    /// <summary>
    /// Case-insensitive match of every whitespace-separated term against operationId, path, summary, tags. tag filters exactly (case-insensitive).
    /// Ranking: exact operationId match first, then operations whose operationId contains every term, then the rest; spec order within a rank.
    /// Empty/null text returns every operation (tag filter still applies).
    /// </summary>
    public IEnumerable<OperationInfo> Search(string? text, string? tag)
    {
        IEnumerable<OperationInfo> ops = _operations;
        if (!string.IsNullOrWhiteSpace(tag))
        {
            var t = tag.Trim();
            ops = ops.Where(o => o.Tags.Any(x => string.Equals(x, t, StringComparison.OrdinalIgnoreCase)));
        }

        if (string.IsNullOrWhiteSpace(text)) return ops.ToList();

        var query = text.Trim();
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return ops
            .Select(o => (Op: o, Hay: $"{o.OperationId} {o.Method} {o.Path} {o.Summary} {string.Join(' ', o.Tags)}"))
            .Where(x => terms.All(term => x.Hay.Contains(term, StringComparison.OrdinalIgnoreCase)))
            .Select(x => (x.Op, Rank:
                string.Equals(x.Op.OperationId, query, StringComparison.OrdinalIgnoreCase) ? 0
                : terms.All(term => x.Op.OperationId.Contains(term, StringComparison.OrdinalIgnoreCase)) ? 1
                : 2))
            .OrderBy(x => x.Rank) // OrderBy is stable: spec order kept within a rank
            .Select(x => x.Op)
            .ToList();
    }

    /// <summary>
    /// Lookup by operationId (case-insensitive) or "METHOD /path" (path with or without the /umbraco/management/api/v1 prefix).
    /// Path comparison is case-insensitive, ignores a trailing slash and a query string, and falls back to
    /// ignoring path-parameter names ("{key}" matches "{id}").
    /// </summary>
    public OperationInfo? Find(string operationIdOrMethodPath)
    {
        if (string.IsNullOrWhiteSpace(operationIdOrMethodPath)) return null;
        var input = operationIdOrMethodPath.Trim();

        var byId = _operations.FirstOrDefault(o => string.Equals(o.OperationId, input, StringComparison.OrdinalIgnoreCase));
        if (byId is not null) return byId;

        var space = input.IndexOfAny([' ', '\t']);
        if (space <= 0) return null;
        var method = input[..space].Trim().ToUpperInvariant();
        var path = NormalizePath(input[(space + 1)..].Trim());

        var candidates = _operations.Where(o => o.Method == method).ToList();
        return candidates.FirstOrDefault(o => string.Equals(o.Path.TrimEnd('/'), path, StringComparison.OrdinalIgnoreCase))
            ?? candidates.FirstOrDefault(o => string.Equals(ParamShape(o.Path.TrimEnd('/')), ParamShape(path), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Request-body shape with $refs resolved into a compact skeleton: { "field": "string|uuid|integer|...", "nested": {...}, "list": [ {...} ] }, oneOf rendered as {"oneOf":[...]}. Null if no body.
    /// Rendering rules (shared with DescribeResponse):
    ///   primitives  → "string", "string(uuid)", "string(date-time)", "integer", "number", "boolean";
    ///                 nullable ones get a " | null" suffix, e.g. "string | null".
    ///   enums       → "enum: A|B|C" (polymorphic "$type" discriminators show up as "enum: TypeName").
    ///   untyped     → "any" (e.g. a property editor value).
    ///   objects     → { "_required": ["alias", ...], "alias": "string", ... }. Required properties are listed
    ///                 in a "_required" array, emitted first and only when non-empty. Maps (additionalProperties)
    ///                 render as { "&lt;key&gt;": valueShape }. Nullable objects render like their non-null shape.
    ///   arrays      → [ itemShape ].
    ///   oneOf/anyOf → { "oneOf": [ ... ] } when more than one non-null variant; allOf parts are merged.
    ///   recursion   → "&lt;recursive: SchemaName&gt;"; past maxDepth nested object/array levels → "&lt;SchemaName&gt;" / "object" / "array".
    /// Non-JSON bodies (multipart/form-data) render the same way: the object's properties are the form fields
    /// (binary file parts show as "string(binary)").
    /// </summary>
    public JsonNode? DescribeBody(OperationInfo op, int maxDepth = 6)
    {
        if (!_raw.TryGetValue(Key(op), out var raw)) return null;
        if (raw.Op["requestBody"] is not JsonObject rbNode || Deref(rbNode) is not JsonObject rb) return null;
        return DescribeContent(rb["content"] as JsonObject, maxDepth);
    }

    /// <summary>
    /// Same skeleton for the 200/201 response body, or null.
    /// Falls back to the first other 2xx response with content. Non-JSON responses (files) render as "binary (&lt;content-type&gt;)".
    /// </summary>
    public JsonNode? DescribeResponse(OperationInfo op, int maxDepth = 6)
    {
        if (!_raw.TryGetValue(Key(op), out var raw)) return null;
        if (raw.Op["responses"] is not JsonObject responses) return null;

        var ordered = new[] { "200", "201" }
            .Concat(responses.Select(r => r.Key).Where(k => k.StartsWith('2') && k is not "200" and not "201").OrderBy(k => k, StringComparer.Ordinal))
            .Concat(["2XX", "2xx"]);
        foreach (var code in ordered)
        {
            if (responses[code] is not JsonObject r || Deref(r) is not JsonObject resp) continue;
            if (resp["content"] is not JsonObject content || content.Count == 0) continue;
            return DescribeContent(content, maxDepth);
        }
        return null;
    }

    // ---------------------------------------------------------------- loading helpers

    private static JsonNode? TryParseSpec(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0) return null;
        try
        {
            var node = JsonNode.Parse(bytes, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return node?["paths"] is JsonObject ? node : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static byte[]? TryReadFile(string file)
    {
        try { return File.ReadAllBytes(file); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static void TryWriteCache(string file, byte[] bytes)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var tmp = file + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, file, overwrite: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static JsonNode? LoadEmbedded()
    {
        var asm = typeof(OpenApiCatalog).Assembly;
        var name = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(EmbeddedSuffix, StringComparison.OrdinalIgnoreCase));
        if (name is null) return null;
        using var stream = asm.GetManifestResourceStream(name);
        if (stream is null) return null;
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return TryParseSpec(ms.ToArray());
    }

    // ---------------------------------------------------------------- operation helpers

    private static string Key(OperationInfo op) => $"{op.Method} {op.Path}";

    private static string? Str(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s : null;

    private static string PickContentType(JsonObject content)
    {
        var keys = content.Select(c => c.Key).ToList();
        return keys.FirstOrDefault(k => k.Equals("application/json", StringComparison.OrdinalIgnoreCase))
            ?? keys.FirstOrDefault(k => k.Contains("json", StringComparison.OrdinalIgnoreCase))
            ?? keys.FirstOrDefault()
            ?? "application/json";
    }

    private IReadOnlyList<OperationParameter> MergeParameters(JsonArray? pathLevel, JsonArray? opLevel)
    {
        var merged = new List<OperationParameter>();
        foreach (var list in new[] { pathLevel, opLevel })
        {
            if (list is null) continue;
            foreach (var pNode in list)
            {
                if (pNode is null || Deref(pNode) is not JsonObject p) continue;
                var name = Str(p["name"]);
                var location = Str(p["in"]);
                if (name is null || location is null) continue;
                var required = location == "path" || (p["required"] is JsonValue rv && rv.TryGetValue<bool>(out var r) && r);
                var param = new OperationParameter(name, location, required, ParamType(p["schema"] ?? p, 0), Str(p["description"]));
                merged.RemoveAll(x => x.Name == name && x.In == location); // operation-level overrides path-level
                merged.Add(param);
            }
        }
        return merged;
    }

    private string? ParamType(JsonNode? schema, int guard)
    {
        if (schema is not JsonObject s || guard > 10) return null;
        if (Str(s["$ref"]) is { } refPath)
        {
            var target = ResolveRef(refPath) as JsonObject;
            if (target is null) return RefName(refPath);
            if (target["enum"] is JsonArray || target["properties"] is null && target["type"] is not null && PrimaryType(target) != "object")
                return ParamType(target, guard + 1);
            return RefName(refPath);
        }
        foreach (var combo in new[] { "oneOf", "anyOf", "allOf" })
            if (s[combo] is JsonArray arr && arr.FirstOrDefault(x => !IsNullSchema(x)) is { } first)
                return ParamType(first, guard + 1);
        if (s["enum"] is JsonArray e) return "enum: " + string.Join('|', e.Where(x => x is not null).Select(x => x!.ToString()));
        var type = PrimaryType(s);
        if (type == "array") return (ParamType(s["items"], guard + 1) ?? "any") + "[]";
        if (type is null) return null;
        return Str(s["format"]) is { } fmt && type == "string" ? $"string({fmt})" : type;
    }

    private static string NormalizePath(string path)
    {
        var q = path.IndexOfAny(['?', '#']);
        if (q >= 0) path = path[..q];
        if (!path.StartsWith('/')) path = "/" + path;
        if (!path.StartsWith("/umbraco/", StringComparison.OrdinalIgnoreCase)) path = ManagementPrefix + path;
        return path.Length > 1 ? path.TrimEnd('/') : path;
    }

    private static string ParamShape(string path)
    {
        var sb = new StringBuilder(path.Length);
        var inBrace = false;
        foreach (var c in path)
        {
            if (c == '{') { inBrace = true; sb.Append("{}"); }
            else if (c == '}') inBrace = false;
            else if (!inBrace) sb.Append(c);
        }
        return sb.ToString();
    }

    // ---------------------------------------------------------------- schema rendering

    private JsonNode? DescribeContent(JsonObject? content, int maxDepth)
    {
        if (content is null || content.Count == 0) return null;
        var ct = PickContentType(content);
        var media = content[ct] as JsonObject;
        var schema = media?["schema"];
        if (schema is null)
            return ct.Contains("json", StringComparison.OrdinalIgnoreCase) ? JsonValue.Create("any") : JsonValue.Create($"binary ({ct})");
        if (!ct.Contains("json", StringComparison.OrdinalIgnoreCase) && !ct.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase)
            && !ct.Equals("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
        {
            var resolved = Deref(schema) as JsonObject;
            if (resolved is null || PrimaryType(resolved) is null or "string")
                return JsonValue.Create($"binary ({ct})");
        }
        return Render(schema, 0, Math.Max(0, maxDepth), new HashSet<string>(StringComparer.Ordinal));
    }

    private JsonNode Render(JsonNode? node, int depth, int maxDepth, HashSet<string> stack)
    {
        if (node is JsonValue bv && bv.TryGetValue<bool>(out _)) return JsonValue.Create("any");
        if (node is not JsonObject s) return JsonValue.Create("any");

        if (Str(s["$ref"]) is { } refPath)
        {
            var name = RefName(refPath);
            if (stack.Contains(refPath)) return JsonValue.Create($"<recursive: {name}>");
            var target = ResolveRef(refPath);
            if (target is null) return JsonValue.Create($"<{name}>");
            if (depth >= maxDepth && IsStructured(target)) return JsonValue.Create($"<{name}>");
            stack.Add(refPath);
            try { return Render(target, depth, maxDepth, stack); }
            finally { stack.Remove(refPath); }
        }

        var nullable = IsNullable(s);

        // oneOf / anyOf: drop null variants; one left → that shape, several → {"oneOf":[...]}
        foreach (var combo in new[] { "oneOf", "anyOf" })
        {
            if (s[combo] is not JsonArray variants) continue;
            var nonNull = variants.Where(v => v is not null && !IsNullSchema(v)).ToList();
            if (nonNull.Count == 0) continue;
            if (nonNull.Count == 1 && s["properties"] is null)
                return WithNull(Render(nonNull[0], depth, maxDepth, stack), nullable || nonNull.Count < variants.Count);
            if (depth >= maxDepth) return JsonValue.Create("oneOf(...)");
            var arr = new JsonArray();
            foreach (var v in nonNull) arr.Add(Render(v, depth, maxDepth, stack));
            return new JsonObject { ["oneOf"] = arr };
        }

        if (s["allOf"] is JsonArray parts)
        {
            var mergedProps = new JsonObject();
            var required = new List<string>();
            var others = new List<JsonNode>();
            foreach (var part in parts)
            {
                var rendered = Render(part, depth, maxDepth, stack);
                if (rendered is JsonObject obj && obj["oneOf"] is null)
                {
                    foreach (var (k, v) in obj.ToList())
                    {
                        if (k == "_required" && v is JsonArray ra) required.AddRange(ra.Select(x => x!.ToString()));
                        else { obj.Remove(k); mergedProps[k] = v; }
                    }
                }
                else others.Add(rendered);
            }
            // sibling properties next to allOf
            if (s["properties"] is JsonObject || s["required"] is JsonArray)
            {
                if (RenderObject(s, depth, maxDepth, stack) is JsonObject own)
                    foreach (var (k, v) in own.ToList())
                    {
                        if (k == "_required" && v is JsonArray ra) required.AddRange(ra.Select(x => x!.ToString()));
                        else { own.Remove(k); mergedProps[k] = v; }
                    }
            }
            if (others.Count == 0 || mergedProps.Count > 0)
            {
                var result = new JsonObject();
                if (required.Count > 0) result["_required"] = new JsonArray(required.Distinct().Select(r => (JsonNode)JsonValue.Create(r)!).ToArray());
                foreach (var (k, v) in mergedProps.ToList()) { mergedProps.Remove(k); result[k] = v; }
                return result;
            }
            if (others.Count == 1) return others[0];
            return new JsonObject { ["allOf"] = new JsonArray(others.ToArray()) };
        }

        if (s["enum"] is JsonArray e)
        {
            var values = e.Where(x => x is not null).Select(x => x!.ToString()).ToList();
            if (e.Any(x => x is null)) nullable = true;
            return WithNull(JsonValue.Create("enum: " + string.Join('|', values)), nullable);
        }
        if (s["const"] is JsonNode c) return JsonValue.Create("enum: " + c);

        var type = PrimaryType(s);
        switch (type)
        {
            case "object":
                return RenderObject(s, depth, maxDepth, stack);
            case "array":
                if (depth >= maxDepth) return JsonValue.Create("array");
                return new JsonArray(Render(s["items"], depth + 1, maxDepth, stack));
            case null:
                return JsonValue.Create(nullable ? "any | null" : "any");
            default:
                var fmt = Str(s["format"]);
                var text = fmt is not null && type == "string" ? $"string({fmt})" : type;
                return WithNull(JsonValue.Create(text), nullable);
        }
    }

    private JsonNode RenderObject(JsonObject s, int depth, int maxDepth, HashSet<string> stack)
    {
        var props = s["properties"] as JsonObject;
        var additional = s["additionalProperties"];
        var hasAdditional = additional is JsonObject;
        if ((props is null || props.Count == 0) && !hasAdditional) return JsonValue.Create(IsNullable(s) ? "object | null" : "object");
        if (depth >= maxDepth) return JsonValue.Create("object");

        var result = new JsonObject();
        if (s["required"] is JsonArray req && req.Count > 0)
            result["_required"] = new JsonArray(req.Where(r => r is not null).Select(r => (JsonNode)JsonValue.Create(r!.ToString())!).ToArray());
        if (props is not null)
            foreach (var (name, prop) in props)
                result[name] = Render(prop, depth + 1, maxDepth, stack);
        if (hasAdditional)
            result["<key>"] = Render(additional, depth + 1, maxDepth, stack);
        return result;
    }

    private static JsonNode WithNull(JsonNode rendered, bool nullable)
    {
        if (!nullable || rendered is not JsonValue v || !v.TryGetValue<string>(out var text) || text.EndsWith(" | null", StringComparison.Ordinal))
            return rendered;
        return JsonValue.Create(text + " | null");
    }

    private bool IsStructured(JsonNode target)
    {
        if (target is not JsonObject t) return false;
        if (t["enum"] is JsonArray) return false;
        if (t["properties"] is not null || t["oneOf"] is not null || t["anyOf"] is not null || t["allOf"] is not null) return true;
        return PrimaryType(t) is "object" or "array";
    }

    private static bool IsNullSchema(JsonNode? node) =>
        node is JsonObject o && o["$ref"] is null && (Str(o["type"]) == "null"
            || o["type"] is JsonArray a && a.Count == 1 && a[0]?.ToString() == "null");

    private static bool IsNullable(JsonObject s)
    {
        if (s["nullable"] is JsonValue n && n.TryGetValue<bool>(out var b) && b) return true;
        if (s["type"] is JsonArray types && types.Any(t => t?.ToString() == "null")) return true;
        foreach (var combo in new[] { "oneOf", "anyOf" })
            if (s[combo] is JsonArray arr && arr.Any(IsNullSchema)) return true;
        return false;
    }

    /// <summary>Main type ignoring "null"; infers object/array from properties/items when "type" is missing.</summary>
    private static string? PrimaryType(JsonObject s)
    {
        switch (s["type"])
        {
            case JsonValue v when v.TryGetValue<string>(out var t) && t != "null":
                return t;
            case JsonArray arr:
                var t2 = arr.Select(x => x?.ToString()).FirstOrDefault(x => x is not null && x != "null");
                if (t2 is not null) return t2;
                break;
        }
        if (s["properties"] is not null || s["additionalProperties"] is JsonObject) return "object";
        if (s["items"] is not null) return "array";
        return null;
    }

    private static string RefName(string refPath)
    {
        var i = refPath.LastIndexOf('/');
        return i >= 0 ? refPath[(i + 1)..] : refPath;
    }

    /// <summary>Follows a $ref (if any) on parameters / requestBodies / responses.</summary>
    private JsonNode? Deref(JsonNode node)
    {
        var current = node;
        for (var i = 0; i < 10 && current is JsonObject o && Str(o["$ref"]) is { } r; i++)
            current = ResolveRef(r);
        return current;
    }

    /// <summary>Local JSON-pointer resolution ("#/components/schemas/X"). External refs are not supported.</summary>
    private JsonNode? ResolveRef(string refPath)
    {
        if (!refPath.StartsWith('#')) return null;
        JsonNode? current = _document;
        foreach (var raw in refPath[1..].Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var seg = Uri.UnescapeDataString(raw).Replace("~1", "/").Replace("~0", "~");
            current = current switch
            {
                JsonObject o => o[seg],
                JsonArray a when int.TryParse(seg, out var idx) && idx >= 0 && idx < a.Count => a[idx],
                _ => null,
            };
            if (current is null) return null;
        }
        return current;
    }
}
