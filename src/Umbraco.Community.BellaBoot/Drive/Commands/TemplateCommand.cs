using System.CommandLine;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Umbraco.Community.BellaBoot.Drive.Core;
using static Umbraco.Community.BellaBoot.Drive.Commands.Structure.StructureLookup;

namespace Umbraco.Community.BellaBoot.Drive.Commands;

public static class TemplateCommand
{
    private static readonly Regex LayoutRegex = new(@"Layout\s*=\s*(null|""[^""]*"")\s*;", RegexOptions.Compiled);

    public static Command Build()
    {
        var command = new Command("template",
            "Razor templates: list, get, create and update. Templates are addressed by alias, name or GUID.\n" +
            "Example: bellaboot drive template list");

        command.Subcommands.Add(BuildList());
        command.Subcommands.Add(BuildGet());
        command.Subcommands.Add(BuildCreate());
        command.Subcommands.Add(BuildUpdate());
        return command;
    }

    private static Argument<string> TemplateArg() => new("template")
    {
        Description = "Template alias, name or GUID. Example: blogPost",
    };

    private static Command BuildList()
    {
        var cmd = new Command("list",
            "All templates: [{id, alias, name, masterTemplate}] (masterTemplate = id of the layout it inherits, if any).\n" +
            "Example: bellaboot drive template list");
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var all = await ListTemplatesAsync(client, ct);
            Output.Json(new JsonArray(all.OrderBy(t => Str(t, "alias"), StringComparer.OrdinalIgnoreCase).Select(t => (JsonNode)new JsonObject
            {
                ["id"] = Str(t, "id"),
                ["alias"] = Str(t, "alias"),
                ["name"] = Str(t, "name"),
                ["masterTemplate"] = Str(t["masterTemplate"] ?? t["layoutTemplate"], "id"),
            }).ToArray()));
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildGet()
    {
        var arg = TemplateArg();
        var cmd = new Command("get",
            "Full template JSON including the Razor content.\n" +
            "Example: bellaboot drive template get blogPost");
        cmd.Arguments.Add(arg);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            Output.Json(await GetTemplateAsync(client, pr.GetValue(arg)!, ct));
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildCreate()
    {
        var name = new Option<string?>("--name") { Description = "Template name. Example: --name \"Blog Post\"" };
        var alias = new Option<string?>("--alias") { Description = "Template alias (also the .cshtml file name). Example: --alias blogPost" };
        var content = new Option<string?>("--content", "-c")
        {
            Description = "Razor content: literal text, @file.cshtml or - for stdin. Default: an empty UmbracoViewPage. Example: --content @Views/blogPost.cshtml",
        };
        var master = new Option<string?>("--master", "-m")
        {
            Description = "Master/layout template (alias, name or GUID); sets Layout = \"<alias>.cshtml\" in the content. Example: --master master",
        };
        var cmd = new Command("create",
            "Create a template. Output: {id, alias, name}.\n" +
            "Example: bellaboot drive template create --name \"Blog Post\" --alias blogPost --master master\n" +
            "Example: bellaboot drive template create --name Home --alias home --content @home.cshtml");
        cmd.Options.Add(name);
        cmd.Options.Add(alias);
        cmd.Options.Add(content);
        cmd.Options.Add(master);
        cmd.SetRunner(async (pr, ct) =>
        {
            var n = pr.GetValue(name);
            var a = pr.GetValue(alias);
            if (string.IsNullOrWhiteSpace(n) || string.IsNullOrWhiteSpace(a))
                throw new CliException(ExitCodes.Usage, "--name and --alias are required. Example: bellaboot drive template create --name \"Blog Post\" --alias blogPost");

            using var client = UmbracoClient.FromParseResult(pr);
            string? masterAlias = null;
            if (pr.GetValue(master) is { Length: > 0 } m)
                masterAlias = Str(await GetTemplateAsync(client, m, ct), "alias");

            var text = ReadText(pr.GetValue(content)) ?? DefaultContent(null);
            if (masterAlias is not null) text = ApplyLayout(text, masterAlias);

            var payload = new JsonObject { ["id"] = NewId(), ["name"] = n, ["alias"] = a, ["content"] = text };
            var response = await client.PostAsync("template", payload, null, ct);
            Output.Json(new JsonObject { ["id"] = response.CreatedId ?? Str(payload, "id"), ["alias"] = a, ["name"] = n });
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildUpdate()
    {
        var arg = TemplateArg();
        var name = new Option<string?>("--name") { Description = "New name. Example: --name \"Article\"" };
        var alias = new Option<string?>("--alias") { Description = "New alias (renames the .cshtml). Example: --alias article" };
        var content = new Option<string?>("--content", "-c")
        {
            Description = "New Razor content: literal text, @file.cshtml or - for stdin. Example: --content @blogPost.cshtml",
        };
        var master = new Option<string?>("--master", "-m")
        {
            Description = "Set the master/layout template (alias, name or GUID) by rewriting Layout = \"...\". Example: --master master",
        };
        var cmd = new Command("update",
            "Update a template's name, alias, content and/or master. Unspecified fields are kept. Output: the updated template.\n" +
            "Example: bellaboot drive template update blogPost --content @blogPost.cshtml\n" +
            "Example: bellaboot drive template update blogPost --name \"Blog article\"");
        cmd.Arguments.Add(arg);
        cmd.Options.Add(name);
        cmd.Options.Add(alias);
        cmd.Options.Add(content);
        cmd.Options.Add(master);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var current = await GetTemplateAsync(client, pr.GetValue(arg)!, ct);
            var id = Str(current, "id")!;
            var text = ReadText(pr.GetValue(content)) ?? Str(current, "content") ?? "";
            if (pr.GetValue(master) is { Length: > 0 } m)
                text = ApplyLayout(text, Str(await GetTemplateAsync(client, m, ct), "alias")!);

            var payload = new JsonObject
            {
                ["name"] = pr.GetValue(name) ?? Str(current, "name"),
                ["alias"] = pr.GetValue(alias) ?? Str(current, "alias"),
                ["content"] = text,
            };
            await client.PutAsync($"template/{id}", payload, null, ct);
            Output.Json(await client.GetAsync($"template/{id}", null, ct));
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static string DefaultContent(string? masterAlias) =>
        "@using Umbraco.Cms.Web.Common.PublishedModels;\n" +
        "@inherits Umbraco.Cms.Web.Common.Views.UmbracoViewPage\n" +
        "@{\n" +
        $"\tLayout = {(masterAlias is null ? "null" : $"\"{masterAlias}.cshtml\"")};\n" +
        "}\n";

    /// <summary>Umbraco derives the master template from the Layout assignment in the Razor content.</summary>
    private static string ApplyLayout(string content, string masterAlias)
    {
        var layout = $"Layout = \"{masterAlias}.cshtml\";";
        if (LayoutRegex.IsMatch(content)) return LayoutRegex.Replace(content, layout, 1);
        return $"@{{\n\t{layout}\n}}\n" + content;
    }
}
