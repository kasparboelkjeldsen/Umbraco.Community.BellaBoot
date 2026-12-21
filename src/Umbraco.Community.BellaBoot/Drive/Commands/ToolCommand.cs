using System.CommandLine;
using System.Text.Json.Nodes;
using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Drive.Commands;

public static class ToolCommand
{
    private static readonly Option<string?> McpVersion = new("--mcp-version")
    { Description = "MCP package version: a major (19) or exact (19.0.0). Default: the site's Umbraco major", Recursive = true };

    private static readonly Option<bool> Refresh = new("--refresh")
    { Description = "Reinstall the MCP package now (it refreshes itself weekly)", Recursive = true };

    public static Command Build()
    {
        var command = new Command("tool", "Run any tool from Umbraco's official MCP server as a one-shot command (needs Node)");
        command.Options.Add(McpVersion);
        command.Options.Add(Refresh);
        command.Subcommands.Add(BuildList());
        command.Subcommands.Add(BuildDescribe());
        command.Subcommands.Add(BuildCall());
        return command;
    }

    private static Command BuildList()
    {
        var search = new Option<string?>("--search") { Description = "Only tools whose name or description contains every word" };
        var collection = new Option<string?>("--collection") { Description = "Only this collection, e.g. document-type" };
        var command = new Command("list", "List the MCP tools the API user can use (descriptions are shortened; describe gives the full text)");
        command.Options.Add(search);
        command.Options.Add(collection);
        command.SetRunner(async (pr, ct) =>
        {
            var words = (pr.GetValue(search) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var wanted = pr.GetValue(collection);
            var tools = McpPackage.ParseToolTable(await RunAsync(pr, ["--list-tools"], ct));
            var matches = tools
                .Where(t => wanted is null || string.Equals((string?)t!["collection"], wanted, StringComparison.OrdinalIgnoreCase))
                .Where(t => words.All(w => $"{t!["name"]} {t["description"]}".Contains(w, StringComparison.OrdinalIgnoreCase)))
                .Select(t => t!.DeepClone())
                .ToArray();
            Output.Json(new JsonObject { ["total"] = matches.Length, ["items"] = new JsonArray(matches) });
            return ExitCodes.Ok;
        });
        return command;
    }

    private static Command BuildDescribe()
    {
        var name = new Argument<string>("name") { Description = "Tool name, e.g. get-document-type-root" };
        var command = new Command("describe", "Show one tool's full description and the JSON Schema of its arguments");
        command.Arguments.Add(name);
        command.SetRunner(async (pr, ct) =>
        {
            Output.Json(McpPackage.ParseOutput(await RunAsync(pr, ["--describe-tool", pr.GetValue(name)!], ct)));
            return ExitCodes.Ok;
        });
        return command;
    }

    private static Command BuildCall()
    {
        var name = new Argument<string>("name") { Description = "Tool name, e.g. get-document-type-root" };
        var toolArgs = new Option<string?>("--args") { Description = "Tool arguments: inline JSON, @file.json or - for stdin", HelpName = "json|@file|-" };
        var command = new Command("call", "Call one tool and print its result");
        command.Arguments.Add(name);
        command.Options.Add(toolArgs);
        command.SetRunner(async (pr, ct) =>
        {
            var body = Inputs.ReadJson(pr.GetValue(toolArgs)) ?? new JsonObject();
            if (body is not JsonObject)
                throw new CliException(ExitCodes.Usage, "--args must be a JSON object.");

            var file = Path.Combine(Path.GetTempPath(), $"bellaboot-tool-{Guid.NewGuid():N}.json");
            try
            {
                await File.WriteAllTextAsync(file, body.ToJsonString(JsonDefaults.Options), ct);
                Output.Json(McpPackage.ParseOutput(await RunAsync(pr, ["--call", pr.GetValue(name)!, "--call-args-file", file], ct)));
                return ExitCodes.Ok;
            }
            finally
            {
                File.Delete(file);
            }
        });
        return command;
    }

    private static async Task<string> RunAsync(ParseResult pr, string[] flags, CancellationToken ct)
    {
        using var client = UmbracoClient.FromParseResult(pr);
        await client.GetAccessTokenAsync(ct);
        var version = await McpPackage.ResolveVersionAsync(client, pr.GetValue(McpVersion), ct);
        var entry = await McpPackage.EnsureInstalledAsync(version, pr.GetValue(Refresh), ct);
        return await McpPackage.RunAsync(entry, client.Settings, flags, ct);
    }
}
