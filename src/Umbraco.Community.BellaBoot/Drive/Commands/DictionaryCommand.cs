using System.CommandLine;
using System.Text.Json.Nodes;
using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Drive.Commands;

public static class DictionaryCommand
{
    public static Command Build()
    {
        var command = new Command("dictionary",
            "Manage dictionary items by key (name), e.g. 'bellaboot drive dictionary set Footer.Copyright --value en-US=\"(c) 2025\" --value da=\"(c) 2025\"'");

        command.Subcommands.Add(BuildList());
        command.Subcommands.Add(BuildGet());
        command.Subcommands.Add(BuildSet());
        command.Subcommands.Add(BuildDelete());
        return command;
    }

    private static Command BuildList()
    {
        var search = new Option<string?>("--search")
        {
            Description = "Only items whose key contains this text (case-insensitive), e.g. --search Footer"
        };
        var cmd = new Command("list",
            "List dictionary items as [{id, key, parentId, parentKey, translatedIsoCodes}]. Example: bellaboot drive dictionary list --search Footer");
        cmd.Options.Add(search);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var all = await FetchAllAsync(client, ct);
            var text = pr.GetValue(search);
            var byId = all.Where(i => i.Id is not null).ToDictionary(i => i.Id!, i => i.Key);
            var result = new JsonArray();
            foreach (var i in all)
            {
                if (!string.IsNullOrEmpty(text) && (i.Key?.Contains(text, StringComparison.OrdinalIgnoreCase) != true))
                    continue;
                result.Add(new JsonObject
                {
                    ["id"] = i.Id,
                    ["key"] = i.Key,
                    ["parentId"] = i.ParentId,
                    ["parentKey"] = i.ParentId is not null && byId.TryGetValue(i.ParentId, out var pk) ? pk : null,
                    ["translatedIsoCodes"] = i.Codes.DeepClone(),
                });
            }
            Output.Json(result);
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildGet()
    {
        var keyArg = new Argument<string>("key") { Description = "Dictionary key (name) or id (GUID), e.g. Footer.Copyright" };
        var cmd = new Command("get",
            "Get a dictionary item with all its translations. Example: bellaboot drive dictionary get Footer.Copyright");
        cmd.Arguments.Add(keyArg);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var id = await ResolveIdAsync(client, pr.GetValue(keyArg)!, ct);
            Output.Json(await client.GetAsync($"dictionary/{id}", ct: ct));
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildSet()
    {
        var keyArg = new Argument<string>("key") { Description = "Dictionary key (name) to create or update, e.g. Footer.Copyright" };
        var value = new Option<string[]>("--value")
        {
            Description = "Translation as <iso>=<text>; repeat per language, e.g. --value en-US=Hello --value da=Hej",
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = false,
            Required = true,
        };
        var parent = new Option<string?>("--parent")
        {
            Description = "Parent dictionary key or id (only used when creating), e.g. --parent Footer"
        };
        var cmd = new Command("set",
            "Upsert a dictionary item: creates it if missing, otherwise merges the given translations into the existing ones. Outputs the item. " +
            "Example: bellaboot drive dictionary set Footer.Copyright --value en-US=\"(c) Acme\" --value da=\"(c) Acme\"");
        cmd.Arguments.Add(keyArg);
        cmd.Options.Add(value);
        cmd.Options.Add(parent);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var key = pr.GetValue(keyArg)!;
            var pairs = Inputs.ParsePairs(pr.GetValue(value));
            var parentRef = pr.GetValue(parent);

            var existingId = await TryResolveIdAsync(client, key, ct);
            string id;
            if (existingId is null)
            {
                var translations = new JsonArray();
                foreach (var (iso, text) in pairs)
                    translations.Add(new JsonObject { ["isoCode"] = iso, ["translation"] = text ?? "" });
                var body = new JsonObject
                {
                    ["name"] = key,
                    ["translations"] = translations,
                };
                if (!string.IsNullOrWhiteSpace(parentRef))
                {
                    var parentId = await ResolveIdAsync(client, parentRef, ct);
                    body["parent"] = new JsonObject { ["id"] = parentId };
                }
                var resp = await client.PostAsync("dictionary", body, ct: ct);
                id = resp.CreatedId ?? throw new CliException(ExitCodes.ApiError, "Dictionary item was created but no id was returned.");
            }
            else
            {
                id = existingId;
                if (!string.IsNullOrWhiteSpace(parentRef))
                    Output.Info("--parent ignored: item already exists (parent is only used on create).");
                var current = await client.GetAsync($"dictionary/{id}", ct: ct);
                var translations = new JsonArray();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var t in current?["translations"]?.AsArray() ?? [])
                {
                    var iso = t?["isoCode"]?.GetValue<string>();
                    if (iso is null) continue;
                    var match = pairs.Keys.FirstOrDefault(k => string.Equals(k, iso, StringComparison.OrdinalIgnoreCase));
                    translations.Add(new JsonObject
                    {
                        ["isoCode"] = iso,
                        ["translation"] = match is not null ? pairs[match] ?? "" : t?["translation"]?.GetValue<string>() ?? "",
                    });
                    seen.Add(iso);
                }
                foreach (var (iso, text) in pairs)
                    if (!seen.Contains(iso))
                        translations.Add(new JsonObject { ["isoCode"] = iso, ["translation"] = text ?? "" });
                await client.PutAsync($"dictionary/{id}", new JsonObject
                {
                    ["name"] = current?["name"]?.GetValue<string>() ?? key,
                    ["translations"] = translations,
                }, ct: ct);
            }
            Output.Json(await client.GetAsync($"dictionary/{id}", ct: ct));
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildDelete()
    {
        var keyArg = new Argument<string>("key") { Description = "Dictionary key (name) or id (GUID) to delete" };
        var cmd = new Command("delete",
            "Delete a dictionary item (and its children). Example: bellaboot drive dictionary delete Footer.Copyright");
        cmd.Arguments.Add(keyArg);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var key = pr.GetValue(keyArg)!;
            var id = await ResolveIdAsync(client, key, ct);
            await client.DeleteAsync($"dictionary/{id}", ct: ct);
            Output.Json(new JsonObject { ["id"] = id, ["key"] = key, ["deleted"] = true });
            return ExitCodes.Ok;
        });
        return cmd;
    }

    // ---- helpers ------------------------------------------------------------------

    private sealed record Item(string? Id, string? Key, string? ParentId, JsonNode Codes);

    private static async Task<List<Item>> FetchAllAsync(UmbracoClient client, CancellationToken ct)
    {
        var list = new List<Item>();
        const int take = 100;
        for (var skip = 0; ; skip += take)
        {
            var page = await client.GetAsync("dictionary", new Dictionary<string, string?>
            {
                ["skip"] = skip.ToString(),
                ["take"] = take.ToString(),
            }, ct);
            var items = page?["items"]?.AsArray();
            if (items is null || items.Count == 0) break;
            foreach (var n in items)
                list.Add(new Item(
                    n?["id"]?.GetValue<string>(),
                    n?["name"]?.GetValue<string>(),
                    n?["parent"]?["id"]?.GetValue<string>(),
                    n?["translatedIsoCodes"]?.DeepClone() ?? new JsonArray()));
            if (items.Count < take) break;
        }
        return list;
    }

    private static async Task<string?> TryResolveIdAsync(UmbracoClient client, string keyOrId, CancellationToken ct)
    {
        if (Inputs.IsGuid(keyOrId))
        {
            var r = await client.SendAsync(HttpMethod.Get, $"dictionary/{keyOrId}", ct: ct);
            if (r.IsSuccess) return keyOrId;
            if (r.StatusCode != 404)
                throw new ApiException(r.StatusCode, "Could not look up dictionary item", r.Json ?? (r.RawBody is null ? null : JsonValue.Create(r.RawBody)));
        }
        var all = await FetchAllAsync(client, ct);
        return all.FirstOrDefault(i => string.Equals(i.Key, keyOrId, StringComparison.OrdinalIgnoreCase))?.Id;
    }

    private static async Task<string> ResolveIdAsync(UmbracoClient client, string keyOrId, CancellationToken ct)
        => await TryResolveIdAsync(client, keyOrId, ct)
           ?? throw new CliException(ExitCodes.NotFound, $"No dictionary item with key or id '{keyOrId}'. Try: bellaboot drive dictionary list");
}
