using System.CommandLine;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Drive.Commands;

public static class OpsCommand
{
    internal const string ApiPrefix = "/umbraco/management/api/v1";

    public static Command Build()
    {
        var command = new Command("ops",
            "Discover Management API operations from the site's OpenAPI spec (cached 24h; --refresh re-fetches).\n"
            + "Examples:\n"
            + "  bellaboot drive ops tags\n"
            + "  bellaboot drive ops list --search \"document publish\"\n"
            + "  bellaboot drive ops list --tag \"Document Type\"\n"
            + "  bellaboot drive ops show GetDocumentById\n"
            + "  bellaboot drive ops show \"PUT /document/{id}/publish\"\n"
            + "Then run an operation with `bellaboot drive call <operationId> --param k=v --body ...`.");

        command.Subcommands.Add(BuildList());
        command.Subcommands.Add(BuildShow());
        command.Subcommands.Add(BuildTags());
        return command;
    }

    internal static Option<bool> RefreshOption() => new("--refresh")
    {
        Description = "Re-fetch the OpenAPI spec from the site instead of using the 24h cache",
    };

    private static Command BuildList()
    {
        var searchOpt = new Option<string?>("--search", "-s")
        {
            Description = "Whitespace-separated terms; every term must match operationId, path, summary or tag (case-insensitive)",
        };
        var tagOpt = new Option<string?>("--tag", "-t")
        {
            Description = "Only operations with this tag (exact, case-insensitive; see `bellaboot drive ops tags`)",
        };
        var refreshOpt = RefreshOption();

        var command = new Command("list",
            "List operations as [{operationId, method, path, summary, tags}] (path without the /umbraco/management/api/v1 prefix).\n"
            + "Examples:\n"
            + "  bellaboot drive ops list --search webhook\n"
            + "  bellaboot drive ops list --tag Media --compact");
        command.Options.Add(searchOpt);
        command.Options.Add(tagOpt);
        command.Options.Add(refreshOpt);

        command.SetRunner(async (pr, ct) =>
        {
            var catalog = await LoadCatalogAsync(pr, pr.GetValue(refreshOpt), ct);
            var ops = catalog.Search(pr.GetValue(searchOpt), pr.GetValue(tagOpt));
            var array = new JsonArray();
            foreach (var op in ops) array.Add(Summary(op));
            if (array.Count == 0)
                Output.Info("No operations matched. Try fewer search terms or `bellaboot drive ops tags`.");
            Output.Json(array);
            return ExitCodes.Ok;
        });
        return command;
    }

    private static Command BuildShow()
    {
        var opArg = new Argument<string>("operation")
        {
            Description = "operationId (e.g. GetDocumentById) or \"METHOD /path\" (e.g. \"GET /document/{id}\")",
        };
        var refreshOpt = RefreshOption();

        var command = new Command("show",
            "Show one operation: parameters, request-body skeleton, response skeleton and a ready-to-run `bellaboot drive call` example.\n"
            + "Examples:\n"
            + "  bellaboot drive ops show GetDocumentById\n"
            + "  bellaboot drive ops show PostDocumentType\n"
            + "  bellaboot drive ops show \"GET /document-type/root\"");
        command.Arguments.Add(opArg);
        command.Options.Add(refreshOpt);

        command.SetRunner(async (pr, ct) =>
        {
            var catalog = await LoadCatalogAsync(pr, pr.GetValue(refreshOpt), ct);
            var op = Resolve(catalog, pr.GetValue(opArg)!);
            var result = Summary(op);

            var parameters = new JsonArray();
            foreach (var p in op.Parameters)
            {
                parameters.Add(new JsonObject
                {
                    ["name"] = p.Name,
                    ["in"] = p.In,
                    ["required"] = p.Required,
                    ["type"] = p.Type,
                    ["description"] = p.Description,
                });
            }
            result["parameters"] = parameters;
            var body = op.HasBody ? catalog.DescribeBody(op) : null;
            result["bodyContentType"] = op.HasBody ? op.BodyContentType : null;
            result["body"] = body?.DeepClone();
            result["response"] = catalog.DescribeResponse(op)?.DeepClone();
            result["example"] = BuildExample(op, body);
            Output.Json(result);
            return ExitCodes.Ok;
        });
        return command;
    }

    private static Command BuildTags()
    {
        var refreshOpt = RefreshOption();
        var command = new Command("tags",
            "List operation tags with counts as [{tag, count}].\n"
            + "Example:\n"
            + "  bellaboot drive ops tags   then   bellaboot drive ops list --tag \"Document\"");
        command.Options.Add(refreshOpt);

        command.SetRunner(async (pr, ct) =>
        {
            var catalog = await LoadCatalogAsync(pr, pr.GetValue(refreshOpt), ct);
            var counts = catalog.Operations
                .SelectMany(o => o.Tags.Count == 0 ? new[] { "(untagged)" } : (IEnumerable<string>)o.Tags)
                .GroupBy(t => t, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
            var array = new JsonArray();
            foreach (var g in counts)
                array.Add(new JsonObject { ["tag"] = g.Key, ["count"] = g.Count() });
            Output.Json(array);
            return ExitCodes.Ok;
        });
        return command;
    }

    // ---------------------------------------------------------------- shared helpers (also used by `call`)

    internal static async Task<OpenApiCatalog> LoadCatalogAsync(ParseResult pr, bool refresh, CancellationToken ct)
    {
        using var client = UmbracoClient.FromParseResult(pr);
        return await OpenApiCatalog.LoadAsync(client, refresh, ct);
    }

    /// <summary>Find by operationId or "METHOD /path"; NotFound with suggestions otherwise.</summary>
    internal static OperationInfo Resolve(OpenApiCatalog catalog, string input)
    {
        var trimmed = input.Trim();
        var op = catalog.Find(trimmed);
        if (op is not null) return op;

        // Suggestions: plain search first, then camel-case split ("GetDocumentByKey" → "Get Document By Key"),
        // then the same minus the leading verb.
        var candidates = catalog.Search(trimmed, null).Take(10).ToList();
        if (candidates.Count == 0)
        {
            var words = Regex.Replace(trimmed, "(?<=[a-z0-9])(?=[A-Z])", " ")
                .Split([' ', '/', '-', '_', '{', '}'], StringSplitOptions.RemoveEmptyEntries)
                .Where(w => !w.Equals("by", StringComparison.OrdinalIgnoreCase) && !w.Equals("id", StringComparison.OrdinalIgnoreCase))
                .ToList();
            candidates = catalog.Search(string.Join(' ', words), null).Take(10).ToList();
            if (candidates.Count == 0 && words.Count > 1)
                candidates = catalog.Search(string.Join(' ', words.Skip(1)), null).Take(10).ToList();
        }

        var suggestions = new JsonArray();
        foreach (var c in candidates)
            suggestions.Add($"{c.OperationId}  ({c.Method} {StripPrefix(c.Path)})");

        throw new CliException(ExitCodes.NotFound,
            $"Unknown operation '{input}'. Use an operationId (e.g. GetDocumentById) or \"METHOD /path\"; "
            + "search with `bellaboot drive ops list --search <text>`.",
            new JsonObject { ["suggestions"] = suggestions });
    }

    internal static string StripPrefix(string path) =>
        path.StartsWith(ApiPrefix, StringComparison.OrdinalIgnoreCase) ? path[ApiPrefix.Length..] : path;

    internal static JsonObject Summary(OperationInfo op)
    {
        var tags = new JsonArray();
        foreach (var t in op.Tags) tags.Add(t);
        return new JsonObject
        {
            ["operationId"] = op.OperationId,
            ["method"] = op.Method,
            ["path"] = StripPrefix(op.Path),
            ["summary"] = op.Summary,
            ["tags"] = tags,
        };
    }

    /// <summary>A ready-to-run command line using required params only (placeholders are &lt;type&gt;).</summary>
    internal static string BuildExample(OperationInfo op, JsonNode? bodySkeleton)
    {
        var sb = new StringBuilder("bellaboot drive call ").Append(op.OperationId);
        foreach (var p in op.Parameters.Where(p => p.Required && !p.In.Equals("header", StringComparison.OrdinalIgnoreCase)))
            sb.Append(" --param ").Append(p.Name).Append("=<").Append(string.IsNullOrEmpty(p.Type) ? "value" : p.Type).Append('>');

        if (op.HasBody)
        {
            var json = bodySkeleton?.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
            if (json is not null && json.Length <= 200 && !json.Contains('\''))
                sb.Append(" --body '").Append(json).Append('\'');
            else
                sb.Append(" --body @body.json");
        }
        return sb.ToString();
    }
}
