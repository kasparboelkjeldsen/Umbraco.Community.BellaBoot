using System.CommandLine;
using System.Text.Json.Nodes;
using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Drive.Commands;

public static class WebhookCommand
{
    public static Command Build()
    {
        var command = new Command("webhook",
            "Manage webhooks. Example: bellaboot drive webhook create --url https://example.com/hook --event Umbraco.ContentPublish");
        command.Subcommands.Add(BuildList());
        command.Subcommands.Add(BuildGet());
        command.Subcommands.Add(BuildEvents());
        command.Subcommands.Add(BuildCreate());
        command.Subcommands.Add(BuildDelete());
        return command;
    }

    private static Command BuildList()
    {
        var cmd = new Command("list", "List all webhooks (id, name, events, url, enabled). Example: bellaboot drive webhook list");
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            Output.Json(await FetchAllAsync(client, "webhook", ct));
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildGet()
    {
        var id = new Argument<string>("id") { Description = "Webhook id (GUID)" };
        var cmd = new Command("get", "Get a webhook with its events, content types and headers. Example: bellaboot drive webhook get 0f3c...");
        cmd.Arguments.Add(id);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            Output.Json(await client.GetAsync($"webhook/{RequireGuid(pr.GetValue(id)!)}", ct: ct));
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildEvents()
    {
        var cmd = new Command("events",
            "List the available webhook event aliases as [{eventName, eventType, alias}]; use the alias with 'webhook create --event'. Example: bellaboot drive webhook events");
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            Output.Json(await FetchAllAsync(client, "webhook/events", ct));
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildCreate()
    {
        var url = new Option<string>("--url")
        {
            Description = "Endpoint the webhook calls, e.g. --url https://example.com/hook",
            Required = true,
        };
        var events = new Option<string[]>("--event")
        {
            Description = "Event alias (see 'webhook events'); repeat for several, e.g. --event Umbraco.ContentPublish. Do not mix event types.",
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = false,
            Required = true,
        };
        var contentTypes = new Option<string[]>("--content-type")
        {
            Description = "Limit to a content type by alias or id; repeat for several, e.g. --content-type blogPost",
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = false,
        };
        var headers = new Option<string[]>("--header")
        {
            Description = "HTTP header as key=value; repeat for several, e.g. --header \"Authorization=Bearer abc\"",
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = false,
        };
        var name = new Option<string?>("--name") { Description = "Optional webhook name, e.g. --name \"Publish notifier\"" };
        var description = new Option<string?>("--description") { Description = "Optional webhook description" };
        var disabled = new Option<bool>("--disabled") { Description = "Create the webhook disabled (default: enabled)" };

        var cmd = new Command("create",
            "Create a webhook and output it. Example: bellaboot drive webhook create --url https://example.com/hook --event Umbraco.ContentPublish --content-type blogPost --header X-Key=abc");
        cmd.Options.Add(url);
        cmd.Options.Add(events);
        cmd.Options.Add(contentTypes);
        cmd.Options.Add(headers);
        cmd.Options.Add(name);
        cmd.Options.Add(description);
        cmd.Options.Add(disabled);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);

            var keys = new JsonArray();
            foreach (var ct1 in pr.GetValue(contentTypes) ?? [])
                keys.Add(await ResolveContentTypeAsync(client, ct1, ct));

            var hdrs = new JsonObject();
            foreach (var (k, v) in Inputs.ParsePairs(pr.GetValue(headers)))
                hdrs[k] = v ?? "";

            var evts = new JsonArray();
            foreach (var e in pr.GetValue(events)!) evts.Add(e);

            var body = new JsonObject
            {
                ["url"] = pr.GetValue(url),
                ["enabled"] = !pr.GetValue(disabled),
                ["events"] = evts,
                ["contentTypeKeys"] = keys,
                ["headers"] = hdrs,
            };
            if (!string.IsNullOrWhiteSpace(pr.GetValue(name))) body["name"] = pr.GetValue(name);
            if (!string.IsNullOrWhiteSpace(pr.GetValue(description))) body["description"] = pr.GetValue(description);

            var resp = await client.PostAsync("webhook", body, ct: ct);
            var id = resp.CreatedId ?? throw new CliException(ExitCodes.ApiError, "Webhook was created but no id was returned.");
            Output.Json(await client.GetAsync($"webhook/{id}", ct: ct));
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildDelete()
    {
        var id = new Argument<string>("id") { Description = "Webhook id (GUID) to delete" };
        var cmd = new Command("delete", "Delete a webhook. Example: bellaboot drive webhook delete 0f3c...");
        cmd.Arguments.Add(id);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var webhookId = RequireGuid(pr.GetValue(id)!);
            await client.DeleteAsync($"webhook/{webhookId}", ct: ct);
            Output.Json(new JsonObject { ["id"] = webhookId, ["deleted"] = true });
            return ExitCodes.Ok;
        });
        return cmd;
    }

    // ---- helpers ------------------------------------------------------------------

    private static string RequireGuid(string id)
        => Inputs.IsGuid(id) ? id : throw new CliException(ExitCodes.Usage, $"'{id}' is not a valid id (GUID). Try: bellaboot drive webhook list");

    private static async Task<JsonArray> FetchAllAsync(UmbracoClient client, string route, CancellationToken ct)
    {
        var result = new JsonArray();
        const int take = 100;
        for (var skip = 0; ; skip += take)
        {
            var page = await client.GetAsync(route, new Dictionary<string, string?>
            {
                ["skip"] = skip.ToString(),
                ["take"] = take.ToString(),
            }, ct);
            var items = page?["items"]?.AsArray();
            if (items is null || items.Count == 0) break;
            foreach (var i in items) result.Add(i?.DeepClone());
            if (items.Count < take) break;
        }
        return result;
    }

    /// <summary>GUID passes through; otherwise search document types and match by alias (or exact name).</summary>
    private static async Task<string> ResolveContentTypeAsync(UmbracoClient client, string aliasOrId, CancellationToken ct)
    {
        if (Inputs.IsGuid(aliasOrId)) return aliasOrId;

        var search = await client.GetAsync("item/document-type/search", new Dictionary<string, string?>
        {
            ["query"] = aliasOrId,
            ["skip"] = "0",
            ["take"] = "50",
        }, ct);
        var candidates = new List<string>();
        foreach (var n in search?["items"]?.AsArray() ?? [])
            if (n?["id"]?.GetValue<string>() is { } cid) candidates.Add(cid);

        string? nameMatch = null;
        foreach (var cid in candidates)
        {
            var dt = await client.GetAsync($"document-type/{cid}", ct: ct);
            if (string.Equals(dt?["alias"]?.GetValue<string>(), aliasOrId, StringComparison.OrdinalIgnoreCase)) return cid;
            if (nameMatch is null && string.Equals(dt?["name"]?.GetValue<string>(), aliasOrId, StringComparison.OrdinalIgnoreCase))
                nameMatch = cid;
        }
        return nameMatch ?? throw new CliException(ExitCodes.NotFound,
            $"No document type with alias or id '{aliasOrId}'. Try: bellaboot drive doctype list");
    }
}
