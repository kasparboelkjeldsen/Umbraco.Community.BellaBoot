using System.CommandLine;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Drive.Commands;

public static class CallCommand
{
    public static Command Build()
    {
        var opArg = new Argument<string>("operation")
        {
            Description = "operationId (e.g. GetDocumentById) or \"METHOD /path\" (e.g. \"GET /document/{id}\"); find them with `bellaboot drive ops list`",
        };
        var paramOpt = new Option<string[]>("--param")
        {
            Description = "Operation parameter name=value (repeatable). Path params fill {placeholders}, query params go to the "
                        + "query string; repeat a query name to send an array (--param id=a --param id=b). Header params are not sent.",
            AllowMultipleArgumentsPerToken = false,
            Arity = ArgumentArity.ZeroOrMore,
        };
        var bodyOpt = new Option<string?>("--body", "-b")
        {
            Description = "JSON request body: inline JSON, @file.json, or - for stdin (see `bellaboot drive ops show <op>` for its shape)",
        };
        var headersOpt = new Option<bool>("--include-headers", "-i")
        {
            Description = "Wrap output as {status, headers, body}",
        };
        var refreshOpt = OpsCommand.RefreshOption();

        var command = new Command("call",
            "Call any Management API operation by operationId, validated against the site's OpenAPI spec. "
            + "Missing/unknown params and a missing body are reported (exit 2) with the expected shape. "
            + "Output is the same as `bellaboot drive api`.\n"
            + "Examples:\n"
            + "  bellaboot drive call GetDocumentById --param id=<guid>\n"
            + "  bellaboot drive call GetTreeDocumentTypeRoot --param skip=0 --param take=100\n"
            + "  bellaboot drive call PostDictionary --body '{\"name\":\"Hello\",\"translations\":[]}'\n"
            + "  bellaboot drive call PutDocumentByIdPublish --param id=<guid> --body @publish.json\n"
            + "  bellaboot drive call \"GET /item/document\" --param id=<guid1> --param id=<guid2>\n"
            + "Discover operations with `bellaboot drive ops list --search <text>` and `bellaboot drive ops show <operationId>`.");
        command.Arguments.Add(opArg);
        command.Options.Add(paramOpt);
        command.Options.Add(bodyOpt);
        command.Options.Add(headersOpt);
        command.Options.Add(refreshOpt);

        command.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var catalog = await OpenApiCatalog.LoadAsync(client, pr.GetValue(refreshOpt), ct);
            var op = OpsCommand.Resolve(catalog, pr.GetValue(opArg)!);

            var pairs = ApiCommand.SplitPairs(pr.GetValue(paramOpt), "--param");
            var (path, queryPairs) = BindParameters(op, pairs);

            var body = Inputs.ReadJson(pr.GetValue(bodyOpt));
            CheckBody(catalog, op, body);

            var (finalPath, query) = ApiCommand.PrepareQuery(path, queryPairs);
            var response = await client.SendAsync(new HttpMethod(op.Method.ToUpperInvariant()), finalPath, body, query, ct);
            ApiCommand.WriteResponse(response, pr.GetValue(headersOpt), $"{op.OperationId} ({op.Method} {OpsCommand.StripPrefix(op.Path)})");
            return ExitCodes.Ok;
        });

        return command;
    }

    /// <summary>
    /// Validates --param pairs against the operation and returns the filled path plus query pairs.
    /// Throws CliException(Usage) for unknown names, duplicated path params and missing required params.
    /// </summary>
    internal static (string Path, List<KeyValuePair<string, string>> Query) BindParameters(
        OperationInfo op, IReadOnlyList<KeyValuePair<string, string>> pairs)
    {
        // Declared params + any {placeholder} in the path the spec forgot to declare.
        var declared = op.Parameters.ToList();
        foreach (Match m in Regex.Matches(op.Path, @"\{([^}]+)\}"))
        {
            var name = m.Groups[1].Value;
            if (!declared.Any(p => p.In.Equals("path", StringComparison.OrdinalIgnoreCase) && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                declared.Add(new OperationParameter(name, "path", true, "string", null));
        }

        // Unknown names
        var unknown = pairs.Select(p => p.Key)
            .Where(k => !declared.Any(d => d.Name.Equals(k, StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (unknown.Count > 0)
        {
            var valid = declared.Count == 0
                ? "this operation takes no parameters"
                : "valid: " + string.Join(", ", declared.Select(Describe));
            throw new CliException(ExitCodes.Usage,
                $"Unknown --param {string.Join(", ", unknown)} for {op.OperationId}; {valid}.",
                new JsonObject { ["parameters"] = ParamsJson(declared) });
        }

        // Group supplied values by canonical param.
        var supplied = new Dictionary<OperationParameter, List<string>>();
        foreach (var (key, value) in pairs)
        {
            var p = declared.First(d => d.Name.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (!supplied.TryGetValue(p, out var list)) supplied[p] = list = [];
            list.Add(value);
        }

        // Missing required (headers/cookies are skipped, so they never count as missing).
        var missing = declared
            .Where(d => d.Required && IsSendable(d) && !supplied.ContainsKey(d))
            .ToList();
        if (missing.Count > 0)
        {
            throw new CliException(ExitCodes.Usage,
                $"Missing required parameter(s) for {op.OperationId}: {string.Join(", ", missing.Select(Describe))}. "
                + $"Pass them as --param name=value. Example: {OpsCommand.BuildExample(op, null)}",
                new JsonObject { ["missing"] = ParamsJson(missing), ["parameters"] = ParamsJson(declared) });
        }

        var skipped = supplied.Keys.Where(p => !IsSendable(p)).Select(p => p.Name)
            .Concat(declared.Where(d => !IsSendable(d) && !supplied.ContainsKey(d)).Select(d => d.Name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (skipped.Count > 0)
            Output.Info($"Note: header/cookie parameter(s) {string.Join(", ", skipped)} are not sent by `call` (not supported); "
                      + "the request goes out without them.");

        var path = op.Path;
        var query = new List<KeyValuePair<string, string>>();
        foreach (var (p, values) in supplied)
        {
            if (p.In.Equals("path", StringComparison.OrdinalIgnoreCase))
            {
                if (values.Count > 1)
                    throw new CliException(ExitCodes.Usage, $"Path parameter '{p.Name}' was given {values.Count} times; pass it once.");
                path = Regex.Replace(path, @"\{" + Regex.Escape(p.Name) + @"\}", Uri.EscapeDataString(values[0]).Replace("$", "$$"),
                    RegexOptions.IgnoreCase);
            }
            else if (p.In.Equals("query", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var v in values) query.Add(new(p.Name, v));
            }
        }

        return (path, query);
    }

    private static void CheckBody(OpenApiCatalog catalog, OperationInfo op, JsonNode? body)
    {
        if (!op.HasBody)
        {
            if (body is not null)
                throw new CliException(ExitCodes.Usage,
                    $"{op.OperationId} ({op.Method} {OpsCommand.StripPrefix(op.Path)}) takes no request body; remove --body.");
            return;
        }

        if (op.BodyContentType is { } ct && ct.Contains("multipart", StringComparison.OrdinalIgnoreCase))
            throw new CliException(ExitCodes.Usage,
                $"{op.OperationId} needs a multipart/form-data upload, which `call` cannot send. "
                + "Use the dedicated upload commands (see `bellaboot drive help`).");

        if (body is null)
        {
            var shape = catalog.DescribeBody(op);
            throw new CliException(ExitCodes.Usage,
                $"{op.OperationId} requires a JSON body: --body '<json>' | --body @file.json | --body - (stdin). "
                + "The expected shape is in details.body.",
                new JsonObject
                {
                    ["contentType"] = op.BodyContentType,
                    ["body"] = shape?.DeepClone(),
                    ["example"] = OpsCommand.BuildExample(op, shape),
                });
        }
    }

    private static bool IsSendable(OperationParameter p) =>
        p.In.Equals("path", StringComparison.OrdinalIgnoreCase) || p.In.Equals("query", StringComparison.OrdinalIgnoreCase);

    private static string Describe(OperationParameter p) =>
        $"{p.Name} ({p.In}, {(string.IsNullOrEmpty(p.Type) ? "string" : p.Type)}{(p.Required ? ", required" : "")})";

    private static JsonArray ParamsJson(IEnumerable<OperationParameter> ps)
    {
        var arr = new JsonArray();
        foreach (var p in ps)
            arr.Add(new JsonObject
            {
                ["name"] = p.Name,
                ["in"] = p.In,
                ["required"] = p.Required,
                ["type"] = p.Type,
                ["description"] = p.Description,
            });
        return arr;
    }
}
