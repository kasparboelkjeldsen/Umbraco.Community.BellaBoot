using System.CommandLine;
using System.Globalization;
using System.Text.Json.Nodes;
using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Drive.Commands;

public static class LanguageCommand
{
    public static Command Build()
    {
        var command = new Command("language",
            "Manage languages by ISO code, e.g. 'bellaboot drive language create da-DK --fallback en-US'");
        command.Subcommands.Add(BuildList());
        command.Subcommands.Add(BuildGet());
        command.Subcommands.Add(BuildCreate());
        command.Subcommands.Add(BuildDelete());
        return command;
    }

    private static Command BuildList()
    {
        var cmd = new Command("list", "List all languages. Example: bellaboot drive language list");
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var result = new JsonArray();
            const int take = 100;
            for (var skip = 0; ; skip += take)
            {
                var page = await client.GetAsync("language", new Dictionary<string, string?>
                {
                    ["skip"] = skip.ToString(),
                    ["take"] = take.ToString(),
                }, ct);
                var items = page?["items"]?.AsArray();
                if (items is null || items.Count == 0) break;
                foreach (var i in items) result.Add(i?.DeepClone());
                if (items.Count < take) break;
            }
            Output.Json(result);
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildGet()
    {
        var iso = new Argument<string>("iso") { Description = "Language ISO code, e.g. da-DK" };
        var cmd = new Command("get", "Get one language by ISO code. Example: bellaboot drive language get da-DK");
        cmd.Arguments.Add(iso);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            Output.Json(await client.GetAsync($"language/{Uri.EscapeDataString(pr.GetValue(iso)!)}", ct: ct));
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildCreate()
    {
        var iso = new Argument<string>("iso") { Description = "Language ISO code, e.g. da-DK" };
        var name = new Option<string?>("--name")
        {
            Description = "Display name (default: the .NET culture name for the ISO code), e.g. --name \"Danish\""
        };
        var isDefault = new Option<bool>("--default") { Description = "Make this the default language" };
        var mandatory = new Option<bool>("--mandatory") { Description = "Make the language mandatory on content" };
        var fallback = new Option<string?>("--fallback") { Description = "Fallback language ISO code, e.g. --fallback en-US" };
        var cmd = new Command("create",
            "Create a language. Outputs the created language. Example: bellaboot drive language create da-DK --fallback en-US --mandatory");
        cmd.Arguments.Add(iso);
        cmd.Options.Add(name);
        cmd.Options.Add(isDefault);
        cmd.Options.Add(mandatory);
        cmd.Options.Add(fallback);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var code = pr.GetValue(iso)!;
            var displayName = pr.GetValue(name);
            if (string.IsNullOrWhiteSpace(displayName))
            {
                try { displayName = CultureInfo.GetCultureInfo(code).EnglishName; }
                catch (CultureNotFoundException)
                {
                    throw new CliException(ExitCodes.Usage, $"Unknown culture '{code}'; pass --name.");
                }
                if (string.IsNullOrWhiteSpace(displayName)) displayName = code;
            }
            await client.PostAsync("language", new JsonObject
            {
                ["isoCode"] = code,
                ["name"] = displayName,
                ["isDefault"] = pr.GetValue(isDefault),
                ["isMandatory"] = pr.GetValue(mandatory),
                ["fallbackIsoCode"] = pr.GetValue(fallback),
            }, ct: ct);
            Output.Json(await client.GetAsync($"language/{Uri.EscapeDataString(code)}", ct: ct));
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildDelete()
    {
        var iso = new Argument<string>("iso") { Description = "Language ISO code to delete, e.g. da-DK" };
        var cmd = new Command("delete", "Delete a language by ISO code. Example: bellaboot drive language delete da-DK");
        cmd.Arguments.Add(iso);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var code = pr.GetValue(iso)!;
            await client.DeleteAsync($"language/{Uri.EscapeDataString(code)}", ct: ct);
            Output.Json(new JsonObject { ["isoCode"] = code, ["deleted"] = true });
            return ExitCodes.Ok;
        });
        return cmd;
    }
}
