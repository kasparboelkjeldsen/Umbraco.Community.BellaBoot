using System.CommandLine;
using System.Text.Json.Nodes;
using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Drive.Commands;

public static class FileCommand
{
    private sealed record Kind(string Name, string Extension, string Noun, string ExamplePath, string ExampleContent);

    private static readonly Kind[] Kinds =
    [
        new("partial-view", ".cshtml", "partial view", "/blocks/hero.cshtml", "@inherits Umbraco.Cms.Web.Common.Views.UmbracoViewPage\\n<h1>Hero</h1>"),
        new("stylesheet", ".css", "stylesheet", "/site/main.css", "body { margin: 0 }"),
        new("script", ".js", "script", "/site/app.js", "console.log('hi');"),
    ];

    public static Command Build()
    {
        var command = new Command("file",
            "Manage Umbraco-hosted files: partial views, stylesheets and scripts. Paths are rooted at the file area, e.g. /blocks/hero.cshtml. " +
            "Example: bellaboot drive file partial-view put /blocks/hero.cshtml --content @hero.cshtml");
        foreach (var kind in Kinds)
            command.Subcommands.Add(BuildKind(kind));
        return command;
    }

    private static Command BuildKind(Kind kind)
    {
        var cmd = new Command(kind.Name, $"Manage {kind.Noun} files ({kind.Extension}).");
        cmd.Subcommands.Add(BuildList(kind));
        cmd.Subcommands.Add(BuildGet(kind));
        cmd.Subcommands.Add(BuildPut(kind));
        cmd.Subcommands.Add(BuildDelete(kind));
        return cmd;
    }

    private static Command BuildList(Kind kind)
    {
        var path = new Option<string?>("--path")
        {
            Description = $"Folder to list (default: the root), e.g. --path {Dir(kind.ExamplePath)}"
        };
        var cmd = new Command("list",
            $"List {kind.Noun} files and folders as [{{name, path, isFolder, hasChildren}}]. Example: bellaboot drive file {kind.Name} list --path {Dir(kind.ExamplePath)}");
        cmd.Options.Add(path);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var folder = pr.GetValue(path);
            var result = new JsonArray();
            const int take = 100;
            for (var skip = 0; ; skip += take)
            {
                var query = new Dictionary<string, string?>
                {
                    ["skip"] = skip.ToString(),
                    ["take"] = take.ToString(),
                };
                string route;
                if (string.IsNullOrWhiteSpace(folder) || folder.Trim('/') == "")
                    route = $"tree/{kind.Name}/root";
                else
                {
                    route = $"tree/{kind.Name}/children";
                    query["parentPath"] = Normalize(folder);
                }
                var page = await client.GetAsync(route, query, ct);
                var items = page?["items"]?.AsArray();
                if (items is null || items.Count == 0) break;
                foreach (var i in items)
                    result.Add(new JsonObject
                    {
                        ["name"] = i?["name"]?.DeepClone(),
                        ["path"] = i?["path"]?.DeepClone(),
                        ["isFolder"] = i?["isFolder"]?.DeepClone(),
                        ["hasChildren"] = i?["hasChildren"]?.DeepClone(),
                    });
                if (items.Count < take) break;
            }
            Output.Json(result);
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildGet(Kind kind)
    {
        var pathArg = new Argument<string>("path") { Description = $"File path, e.g. {kind.ExamplePath}" };
        var cmd = new Command("get",
            $"Get a {kind.Noun} (name, path, content). Example: bellaboot drive file {kind.Name} get {kind.ExamplePath}");
        cmd.Arguments.Add(pathArg);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            Output.Json(await client.GetAsync($"{kind.Name}/{Encode(WithExt(pr.GetValue(pathArg)!, kind))}", ct: ct));
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildPut(Kind kind)
    {
        var pathArg = new Argument<string>("path")
        {
            Description = $"File path, e.g. {kind.ExamplePath} (extension {kind.Extension} is added if missing; folders are created as needed)"
        };
        var content = new Option<string>("--content")
        {
            Description = $"File content: literal text, or @path/to/local-file to read it from disk, e.g. --content @local{kind.Extension}",
            Required = true,
        };
        var cmd = new Command("put",
            $"Create or update a {kind.Noun}. Outputs {{path, created}} or {{path, updated}}. Example: bellaboot drive file {kind.Name} put {kind.ExamplePath} --content @local{kind.Extension}");
        cmd.Arguments.Add(pathArg);
        cmd.Options.Add(content);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var path = WithExt(pr.GetValue(pathArg)!, kind);
            var text = ReadText(pr.GetValue(content)!);
            var encoded = Encode(path);

            var existing = await client.SendAsync(HttpMethod.Get, $"{kind.Name}/{encoded}", ct: ct);
            if (existing.IsSuccess)
            {
                await client.PutAsync($"{kind.Name}/{encoded}", new JsonObject { ["content"] = text }, ct: ct);
                Output.Json(new JsonObject { ["path"] = path, ["updated"] = true });
                return ExitCodes.Ok;
            }
            if (existing.StatusCode != 404)
                throw new ApiException(existing.StatusCode, $"Could not look up {kind.Noun} '{path}'",
                    existing.Json ?? (existing.RawBody is null ? null : JsonValue.Create(existing.RawBody)));

            var slash = path.LastIndexOf('/');
            var parent = slash > 0 ? path[..slash] : null;
            var fileName = path[(slash + 1)..];
            if (parent is not null)
                await EnsureFoldersAsync(client, kind, parent, ct);

            var body = new JsonObject { ["name"] = fileName, ["content"] = text };
            if (parent is not null) body["parent"] = new JsonObject { ["path"] = parent };
            await client.PostAsync(kind.Name, body, ct: ct);
            Output.Json(new JsonObject { ["path"] = path, ["created"] = true });
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildDelete(Kind kind)
    {
        var pathArg = new Argument<string>("path") { Description = $"File path to delete, e.g. {kind.ExamplePath}" };
        var cmd = new Command("delete",
            $"Delete a {kind.Noun}. Example: bellaboot drive file {kind.Name} delete {kind.ExamplePath}");
        cmd.Arguments.Add(pathArg);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var path = WithExt(pr.GetValue(pathArg)!, kind);
            await client.DeleteAsync($"{kind.Name}/{Encode(path)}", ct: ct);
            Output.Json(new JsonObject { ["path"] = path, ["deleted"] = true });
            return ExitCodes.Ok;
        });
        return cmd;
    }

    // ---- helpers ------------------------------------------------------------------

    private static async Task EnsureFoldersAsync(UmbracoClient client, Kind kind, string folderPath, CancellationToken ct)
    {
        var current = "";
        foreach (var segment in folderPath.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var parent = current == "" ? null : current;
            current += "/" + segment;
            var probe = await client.SendAsync(HttpMethod.Get, $"{kind.Name}/folder/{Encode(current)}", ct: ct);
            if (probe.IsSuccess) continue;
            if (probe.StatusCode != 404)
                throw new ApiException(probe.StatusCode, $"Could not look up folder '{current}'",
                    probe.Json ?? (probe.RawBody is null ? null : JsonValue.Create(probe.RawBody)));
            var body = new JsonObject { ["name"] = segment };
            if (parent is not null) body["parent"] = new JsonObject { ["path"] = parent };
            await client.PostAsync($"{kind.Name}/folder", body, ct: ct);
        }
    }

    private static string Normalize(string path)
    {
        var p = path.Trim().Replace('\\', '/');
        return p.StartsWith('/') ? p : "/" + p;
    }

    private static string WithExt(string path, Kind kind)
    {
        var p = Normalize(path);
        return p.EndsWith(kind.Extension, StringComparison.OrdinalIgnoreCase) ? p : p + kind.Extension;
    }

    // "/blocks/hero.cshtml" -> "%2Fblocks%2Fhero.cshtml" (how the Umbraco backoffice / MCP address file system items)
    private static string Encode(string path) => Uri.EscapeDataString(path);

    private static string Dir(string path) => path[..path.LastIndexOf('/')] is { Length: > 0 } d ? d : "/";

    /// <summary>"@file" reads that local file when it exists; otherwise the value is literal text.</summary>
    private static string ReadText(string value)
    {
        if (value.StartsWith('@') && value.Length > 1)
        {
            var file = value[1..];
            if (File.Exists(file)) return File.ReadAllText(file);
            var looksLikePath = !file.Any(char.IsWhiteSpace) && (file.Contains('/') || file.Contains('\\') || file.Contains('.'));
            if (looksLikePath)
                throw new CliException(ExitCodes.Usage, $"File not found: '{file}' (--content @file reads a local file; to pass literal text starting with '@' include a space or newline).");
        }
        return value;
    }
}
