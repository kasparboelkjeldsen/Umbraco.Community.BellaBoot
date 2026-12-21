using System.CommandLine;
using System.Text;
using System.Text.Json.Nodes;
using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Drive.Commands;

public static class ApiCommand
{
    internal static readonly string[] KnownMethods = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"];

    public static Command Build()
    {
        var methodArg = new Argument<string>("method")
        {
            Description = "HTTP method, any case: GET, POST, PUT, PATCH, DELETE",
        };
        var pathArg = new Argument<string>("path")
        {
            Description = "API path. Relative paths get /umbraco/management/api/v1/ prepended (e.g. document/<id>); "
                        + "paths starting with /umbraco are used as-is. A ?query suffix is allowed.",
        };
        var bodyOpt = new Option<string?>("--body", "-b")
        {
            Description = "JSON request body: inline JSON, @file.json, or - for stdin",
        };
        var queryOpt = new Option<string[]>("--query", "-q")
        {
            Description = "Query parameter k=v (repeatable; repeat a key to send an array, e.g. --query id=a --query id=b)",
            AllowMultipleArgumentsPerToken = false,
            Arity = ArgumentArity.ZeroOrMore,
        };
        var headersOpt = new Option<bool>("--include-headers", "-i")
        {
            Description = "Wrap output as {status, headers, body}",
        };

        var command = new Command("api",
            "Raw Management API request (escape hatch for anything without a dedicated command). "
            + "Prints the JSON response body; for empty bodies prints {status, createdId, location}. "
            + "Non-2xx → error JSON on stderr, exit 1 (3 auth, 4 not found).\n"
            + "Examples:\n"
            + "  bellaboot drive api GET document-type/root --query take=50\n"
            + "  bellaboot drive api get /umbraco/management/api/v1/document/<guid>\n"
            + "  bellaboot drive api POST dictionary --body '{\"name\":\"Hello\",\"translations\":[]}'\n"
            + "  bellaboot drive api PUT document/<guid> --body @doc.json\n"
            + "  bellaboot drive api DELETE document/<guid> --include-headers\n"
            + "Tip: `bellaboot drive ops list --search <text>` finds endpoints; `bellaboot drive call` validates params against the spec.");
        command.Arguments.Add(methodArg);
        command.Arguments.Add(pathArg);
        command.Options.Add(bodyOpt);
        command.Options.Add(queryOpt);
        command.Options.Add(headersOpt);

        command.SetRunner(async (pr, ct) =>
        {
            var method = ParseMethod(pr.GetValue(methodArg)!);
            var path = pr.GetValue(pathArg)!;
            var body = Inputs.ReadJson(pr.GetValue(bodyOpt));
            var pairs = SplitPairs(pr.GetValue(queryOpt), "--query");
            var includeHeaders = pr.GetValue(headersOpt);

            var (finalPath, query) = PrepareQuery(path, pairs);

            using var client = UmbracoClient.FromParseResult(pr);
            var response = await client.SendAsync(method, finalPath, body, query, ct);
            WriteResponse(response, includeHeaders, $"{method.Method} {path}");
            return ExitCodes.Ok;
        });

        return command;
    }

    internal static HttpMethod ParseMethod(string value)
    {
        var upper = value.Trim().ToUpperInvariant();
        if (!KnownMethods.Contains(upper))
            throw new CliException(ExitCodes.Usage,
                $"Unknown HTTP method '{value}'. Use one of: {string.Join(", ", KnownMethods)}.");
        return new HttpMethod(upper);
    }

    /// <summary>
    /// Splits repeated "key=value" strings, keeping order and duplicate keys (needed for array query params).
    /// Value may contain '='. Missing '=' or empty key → CliException(Usage).
    /// </summary>
    internal static List<KeyValuePair<string, string>> SplitPairs(IEnumerable<string>? raw, string optionName)
    {
        var list = new List<KeyValuePair<string, string>>();
        if (raw is null) return list;
        foreach (var item in raw)
        {
            var idx = item.IndexOf('=');
            if (idx <= 0)
                throw new CliException(ExitCodes.Usage, $"{optionName} expects key=value, got '{item}'.");
            list.Add(new(item[..idx].Trim(), item[(idx + 1)..]));
        }
        return list;
    }

    /// <summary>
    /// Merges any "?a=b" suffix of <paramref name="path"/> with <paramref name="pairs"/>.
    /// Unique keys → returned as a query dictionary (the UmbracoClient contract).
    /// Repeated keys (arrays) can't be expressed in a dictionary, so then the whole query string is
    /// encoded onto the path and the dictionary is null.
    /// </summary>
    internal static (string Path, IDictionary<string, string?>? Query) PrepareQuery(
        string path, IEnumerable<KeyValuePair<string, string>> pairs)
    {
        var all = new List<KeyValuePair<string, string>>();
        var q = path.IndexOf('?');
        if (q >= 0)
        {
            foreach (var part in path[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = part.IndexOf('=');
                var k = Uri.UnescapeDataString((eq < 0 ? part : part[..eq]).Replace('+', ' '));
                var v = eq < 0 ? "" : Uri.UnescapeDataString(part[(eq + 1)..].Replace('+', ' '));
                all.Add(new(k, v));
            }
            path = path[..q];
        }
        all.AddRange(pairs);
        if (all.Count == 0) return (path, null);

        var hasDuplicates = all.GroupBy(p => p.Key, StringComparer.Ordinal).Any(g => g.Count() > 1);
        if (!hasDuplicates)
            return (path, all.ToDictionary(p => p.Key, p => (string?)p.Value, StringComparer.Ordinal));

        var sb = new StringBuilder(path).Append('?');
        sb.AppendJoin('&', all.Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));
        return (sb.ToString(), null);
    }

    /// <summary>Shared by `api` and `call`: print a success response or throw ApiException for non-2xx.</summary>
    internal static void WriteResponse(ApiResponse response, bool includeHeaders, string requestLabel)
    {
        var body = BodyNode(response);

        if (!response.IsSuccess)
        {
            var details = includeHeaders ? Wrap(response, body) : body;
            throw new ApiException(response.StatusCode, ErrorMessage(response, requestLabel), details);
        }

        if (includeHeaders)
        {
            Output.Json(Wrap(response, body));
            return;
        }

        if (body is not null)
        {
            Output.Json(body);
            return;
        }

        // Empty body (typical for 201 Created / 200 on PUT / DELETE): summarize.
        var summary = new JsonObject { ["status"] = response.StatusCode };
        summary["createdId"] = response.CreatedId;
        summary["location"] = Header(response, "Location");
        Output.Json(summary);
    }

    private static JsonNode? BodyNode(ApiResponse response)
    {
        if (response.Json is not null) return response.Json.DeepClone();
        if (!string.IsNullOrEmpty(response.RawBody))
        {
            // Non-JSON text body (e.g. plain text or HTML): keep it, but still emit JSON.
            return new JsonObject
            {
                ["status"] = response.StatusCode,
                ["contentType"] = response.ContentType,
                ["text"] = response.RawBody,
            };
        }
        return null;
    }

    private static JsonObject Wrap(ApiResponse response, JsonNode? body)
    {
        var headers = new JsonObject();
        foreach (var (k, v) in response.Headers.OrderBy(h => h.Key, StringComparer.OrdinalIgnoreCase))
            headers[k] = v;
        return new JsonObject
        {
            ["status"] = response.StatusCode,
            ["headers"] = headers,
            ["body"] = body,
        };
    }

    private static string? Header(ApiResponse response, string name)
    {
        if (response.Headers.TryGetValue(name, out var v)) return v;
        foreach (var (k, val) in response.Headers)
            if (string.Equals(k, name, StringComparison.OrdinalIgnoreCase)) return val;
        return null;
    }

    private static string ErrorMessage(ApiResponse response, string requestLabel)
    {
        string? title = null, detail = null;
        if (response.Json is JsonObject problem)
        {
            title = problem["title"] is JsonValue t && t.TryGetValue<string>(out var ts) ? ts : null;
            detail = problem["detail"] is JsonValue d && d.TryGetValue<string>(out var ds) ? ds : null;
        }
        var msg = $"{requestLabel} failed with HTTP {response.StatusCode}";
        if (!string.IsNullOrWhiteSpace(title)) msg += $": {title}";
        if (!string.IsNullOrWhiteSpace(detail) && detail != title) msg += $" ({detail})";
        return msg;
    }
}
