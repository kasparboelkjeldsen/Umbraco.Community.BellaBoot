using System.CommandLine;
using System.Text.Json.Nodes;
using Umbraco.Community.BellaBoot.Drive.Commands.Content;
using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Drive.Commands;

public static class ContentCommand
{
    private const string RefHelp =
        "Document reference: a GUID or a name path from the root, case-insensitive (e.g. \"WWW/About us\" or 3fa85f64-5717-4562-b3fc-2c963f66afa6)";

    public static Command Build()
    {
        var command = new Command("content",
            "Read and write documents (content nodes) using GUIDs or name paths like \"WWW/About us\".\n" +
            "Examples:\n" +
            "  bellaboot drive content root\n" +
            "  bellaboot drive content get \"WWW/About us\" --culture en-US\n" +
            "  bellaboot drive content create --doctype textPage --name \"News\" --parent WWW --values '{\"title\":\"Hi\"}' --publish");

        command.Subcommands.Add(BuildRoot());
        command.Subcommands.Add(BuildChildren());
        command.Subcommands.Add(BuildGet());
        command.Subcommands.Add(BuildSearch());
        command.Subcommands.Add(BuildCreate());
        command.Subcommands.Add(BuildUpdate());
        command.Subcommands.Add(BuildPublish());
        command.Subcommands.Add(BuildUnpublish());
        command.Subcommands.Add(BuildDelete());
        command.Subcommands.Add(BuildMove());
        return command;
    }

    // ---- option factories -------------------------------------------------------------------

    internal static Argument<string> RefArg(string name = "ref", string? description = null) =>
        new(name) { Description = description ?? RefHelp };

    internal static Option<int> TakeOpt(int defaultValue = 100) =>
        new("--take") { Description = $"Max items to return (default {defaultValue}). Example: --take 20", DefaultValueFactory = _ => defaultValue };

    internal static Option<int> SkipOpt() =>
        new("--skip") { Description = "Items to skip for paging (default 0). Example: --skip 100", DefaultValueFactory = _ => 0 };

    private static Option<string?> CultureOpt(string description) =>
        new("--culture", "-c") { Description = description };

    private static Option<string?> ValuesOpt() =>
        new("--values")
        {
            Description =
                "Property values: a friendly map '{\"title\":\"Hi\",\"bodyText\":\"<p>x</p>\"}' or the raw API array " +
                "'[{\"alias\":\"title\",\"culture\":null,\"segment\":null,\"value\":\"Hi\"}]'. Inline JSON, @file.json, or - for stdin. " +
                "Friendly map: --culture applies only to culture-variant properties; plain strings are wrapped for RichText " +
                "({markup}), MediaPicker3 (GUIDs -> [{key, mediaKey}]) and Tags (comma list). Example: --values @values.json",
        };

    // ---- commands ---------------------------------------------------------------------------

    private static Command BuildRoot()
    {
        var take = TakeOpt();
        var skip = SkipOpt();
        var culture = CultureOpt("Culture used for names/published state. Example: --culture da-DK");
        var cmd = new Command("root",
            "List top-level documents: [{id, name, documentType, published, hasChildren}].\nExample: bellaboot drive content root --take 20");
        cmd.Options.Add(take);
        cmd.Options.Add(skip);
        cmd.Options.Add(culture);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var lookups = new ContentLookups(client);
            var tree = new ContentTree(client, "document");
            var (items, total) = await tree.PageAsync(null, pr.GetValue(skip), pr.GetValue(take), ct);
            Output.Json(await SummarizeAll(items, lookups, pr.GetValue(culture), ct));
            MoreNote(items.Count, pr.GetValue(skip), total);
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildChildren()
    {
        var reference = RefArg("parent", "Parent document: GUID or name path. Example: \"WWW/News\"");
        var take = TakeOpt();
        var skip = SkipOpt();
        var culture = CultureOpt("Culture used for names/published state. Example: --culture da-DK");
        var cmd = new Command("children",
            "List the children of a document (same shape as root).\nExamples:\n  bellaboot drive content children WWW\n  bellaboot drive content children \"WWW/News\" --take 50 --skip 50");
        cmd.Arguments.Add(reference);
        cmd.Options.Add(take);
        cmd.Options.Add(skip);
        cmd.Options.Add(culture);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var lookups = new ContentLookups(client);
            var tree = new ContentTree(client, "document");
            var parentId = await tree.ResolveIdAsync(pr.GetValue(reference)!, ct);
            var (items, total) = await tree.PageAsync(parentId, pr.GetValue(skip), pr.GetValue(take), ct);
            Output.Json(await SummarizeAll(items, lookups, pr.GetValue(culture), ct));
            MoreNote(items.Count, pr.GetValue(skip), total);
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildGet()
    {
        var reference = RefArg();
        var culture = CultureOpt("Also return \"valuesByAlias\": {alias: value} for this culture (plus invariant values). Example: --culture en-US");
        var cmd = new Command("get",
            "Get the full document JSON (document/{id}), plus \"documentTypeAlias\".\n" +
            "Examples:\n  bellaboot drive content get \"WWW/About us\"\n  bellaboot drive content get 3fa85f64-5717-4562-b3fc-2c963f66afa6 --culture en-US");
        cmd.Arguments.Add(reference);
        cmd.Options.Add(culture);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var lookups = new ContentLookups(client);
            var id = await new ContentTree(client, "document").ResolveIdAsync(pr.GetValue(reference)!, ct);
            var doc = await GetDocumentAsync(client, id, ct);
            var dtAlias = await lookups.AliasOfAsync("document-type", J.Str(doc["documentType"]?["id"]), ct);
            if (dtAlias is not null) doc["documentTypeAlias"] = dtAlias;

            var c = pr.GetValue(culture);
            if (!string.IsNullOrWhiteSpace(c))
            {
                var map = new JsonObject();
                // invariant first, then culture-specific overrides
                foreach (var v in J.Objects(doc["values"]).Where(v => J.Str(v["segment"]) is null)
                             .OrderBy(v => J.Str(v["culture"]) is null ? 0 : 1))
                {
                    var vc = J.Str(v["culture"]);
                    if (vc is not null && !J.SameCulture(vc, c)) continue;
                    if (J.Str(v["alias"]) is { } alias) map[alias] = v["value"]?.DeepClone();
                }
                doc["valuesByAlias"] = map;
            }
            Output.Json(doc);
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildSearch()
    {
        var query = new Argument<string>("query") { Description = "Text to search for in document names. Example: \"about\"" };
        var take = TakeOpt(50);
        var skip = SkipOpt();
        var culture = CultureOpt("Culture to search/display names in. Example: --culture en-US");
        var parent = new Option<string?>("--parent") { Description = "Only search below this document (GUID or name path). Example: --parent WWW" };
        var cmd = new Command("search",
            "Search documents by name (item/document/search): [{id, name, documentType, published, hasChildren, parentId}].\n" +
            "Examples:\n  bellaboot drive content search \"about\"\n  bellaboot drive content search news --parent WWW --take 10");
        cmd.Arguments.Add(query);
        cmd.Options.Add(take);
        cmd.Options.Add(skip);
        cmd.Options.Add(culture);
        cmd.Options.Add(parent);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var lookups = new ContentLookups(client);
            var parentId = await new ContentTree(client, "document").ResolveParentAsync(pr.GetValue(parent), ct);
            var c = pr.GetValue(culture);
            var result = await client.GetAsync("item/document/search", new Dictionary<string, string?>
            {
                ["query"] = pr.GetValue(query),
                ["skip"] = pr.GetValue(skip).ToString(),
                ["take"] = pr.GetValue(take).ToString(),
                ["culture"] = c,
                ["parentId"] = parentId,
            }, ct);
            var items = J.Objects(result is JsonObject o ? o["items"] : result).ToList();
            var arr = new JsonArray();
            foreach (var item in items)
            {
                var s = await ContentTree.SummarizeDocumentAsync(item, lookups, c, ct);
                s["parentId"] = J.Str(item["parent"]?["id"]);
                arr.Add(s);
            }
            Output.Json(arr);
            if (result is JsonObject ro && (int?)ro["total"] is { } total) MoreNote(items.Count, pr.GetValue(skip), total);
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildCreate()
    {
        var doctype = new Option<string>("--doctype", "-t") { Description = "Document type alias or GUID. Example: --doctype textPage", Required = true };
        var name = new Option<string>("--name", "-n") { Description = "Node name. Example: --name \"About us\"", Required = true };
        var parent = new Option<string?>("--parent") { Description = "Parent document (GUID or name path); omit for root. Example: --parent \"WWW\"" };
        var culture = CultureOpt("Culture for the name and culture-variant values (defaults to the default language when the doc type varies by culture). Example: --culture en-US");
        var values = ValuesOpt();
        var template = new Option<string?>("--template") { Description = "Template alias or GUID (default: the doc type's default template). Example: --template textPage" };
        var publish = new Option<bool>("--publish") { Description = "Publish right after creating. Example: --publish" };
        var cmd = new Command("create",
            "Create a document. Output {id, name, culture, published}.\n" +
            "Examples:\n" +
            "  bellaboot drive content create --doctype textPage --name \"About us\" --parent WWW --values '{\"title\":\"About\"}' --publish\n" +
            "  bellaboot drive content create -t blogPost -n \"Hej\" --parent \"WWW/Blog\" --culture da-DK --values @post.json");
        cmd.Options.Add(doctype);
        cmd.Options.Add(name);
        cmd.Options.Add(parent);
        cmd.Options.Add(culture);
        cmd.Options.Add(values);
        cmd.Options.Add(template);
        cmd.Options.Add(publish);
        cmd.SetRunner(async (pr, ct) =>
        {
            var valuesInput = Inputs.ReadJson(pr.GetValue(values));
            using var client = UmbracoClient.FromParseResult(pr);
            var lookups = new ContentLookups(client);
            var tree = new ContentTree(client, "document");

            var dt = await lookups.ResolveAsync("document-type", pr.GetValue(doctype)!, ct);
            var dtId = J.Str(dt["id"])!;
            var dtAlias = J.Str(dt["alias"]) ?? dtId;
            var variesByCulture = J.Bool(dt["variesByCulture"]);
            var c = await EffectiveCultureAsync(lookups, variesByCulture, pr.GetValue(culture), ct);

            var parentId = await tree.ResolveParentAsync(pr.GetValue(parent), ct);

            string? templateId = null;
            var templateRef = pr.GetValue(template);
            if (!string.IsNullOrWhiteSpace(templateRef))
                templateId = J.Str((await lookups.ResolveAsync("template", templateRef, ct))["id"]);
            else
                templateId = J.Str(dt["defaultTemplate"]?["id"]);

            var props = await lookups.PropertiesAsync("document-type", dt, ct);
            var valueArray = await ContentValues.BuildAsync(valuesInput, props, c, dtAlias, lookups, ct);

            var id = Guid.NewGuid().ToString();
            var nodeName = pr.GetValue(name)!;
            var body = new JsonObject
            {
                ["id"] = id,
                ["documentType"] = J.RefId(dtId),
                ["parent"] = J.RefId(parentId),
                ["template"] = J.RefId(templateId),
                ["values"] = valueArray,
                ["variants"] = new JsonArray(new JsonObject { ["culture"] = c, ["segment"] = null, ["name"] = nodeName }),
            };
            var response = await client.PostAsync("document", body, ct: ct);
            id = response.CreatedId ?? id;

            var published = false;
            if (pr.GetValue(publish))
            {
                await PublishAsync(client, id, [c], ct);
                published = true;
            }

            Output.Json(new JsonObject { ["id"] = id, ["name"] = nodeName, ["culture"] = c, ["published"] = published });
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildUpdate()
    {
        var reference = RefArg();
        var name = new Option<string?>("--name", "-n") { Description = "New name (for --culture when the doc varies by culture). Example: --name \"About\"" };
        var culture = CultureOpt("Culture for the name and culture-variant values (defaults to the default language for variant docs). Example: --culture en-US");
        var values = ValuesOpt();
        var publish = new Option<bool>("--publish") { Description = "Publish after saving (the given culture, or invariant). Example: --publish" };
        var cmd = new Command("update",
            "Update a document: GET, merge values by alias+culture, PUT document/{id}. Output {id, name, culture, published, state}.\n" +
            "Examples:\n" +
            "  bellaboot drive content update \"WWW/About us\" --values '{\"title\":\"New title\"}' --publish\n" +
            "  bellaboot drive content update 3fa85f64-5717-4562-b3fc-2c963f66afa6 --culture da-DK --name \"Om os\"");
        cmd.Arguments.Add(reference);
        cmd.Options.Add(name);
        cmd.Options.Add(culture);
        cmd.Options.Add(values);
        cmd.Options.Add(publish);
        cmd.SetRunner(async (pr, ct) =>
        {
            var valuesInput = Inputs.ReadJson(pr.GetValue(values));
            var newName = pr.GetValue(name);
            using var client = UmbracoClient.FromParseResult(pr);
            var lookups = new ContentLookups(client);
            var id = await new ContentTree(client, "document").ResolveIdAsync(pr.GetValue(reference)!, ct);
            var doc = await GetDocumentAsync(client, id, ct);
            var dt = await lookups.GetByIdAsync("document-type", J.Str(doc["documentType"]?["id"])!, ct);
            var variesByCulture = J.Bool(dt["variesByCulture"]);
            var c = await EffectiveCultureAsync(lookups, variesByCulture, pr.GetValue(culture), ct);

            JsonArray valueArray;
            if (valuesInput is not null)
            {
                var props = await lookups.PropertiesAsync("document-type", dt, ct);
                var updates = await ContentValues.BuildAsync(valuesInput, props, c, J.Str(dt["alias"]) ?? "", lookups, ct);
                valueArray = ContentValues.Merge(doc["values"], updates);
            }
            else valueArray = ContentValues.ToRequest(doc["values"]);

            var variants = new JsonArray();
            var hasTarget = false;
            foreach (var v in J.Objects(doc["variants"]))
            {
                var vc = J.Str(v["culture"]);
                var vn = J.Str(v["name"]);
                if (J.SameCulture(vc, c))
                {
                    hasTarget = true;
                    if (newName is not null) vn = newName;
                }
                variants.Add(new JsonObject { ["culture"] = vc, ["segment"] = J.Str(v["segment"]), ["name"] = vn });
            }
            if (!hasTarget && newName is not null)
                variants.Add(new JsonObject { ["culture"] = c, ["segment"] = null, ["name"] = newName });
            else if (!hasTarget && valuesInput is not null && variesByCulture)
                Output.Info($"Culture '{c}' has no variant yet; pass --name to create it, or the save may be rejected.");

            await client.PutAsync($"document/{id}", new JsonObject
            {
                ["template"] = doc["template"]?.DeepClone(),
                ["values"] = valueArray,
                ["variants"] = variants,
            }, ct: ct);

            if (pr.GetValue(publish)) await PublishAsync(client, id, [c], ct);

            var after = await GetDocumentAsync(client, id, ct);
            var variant = J.Objects(after["variants"]).FirstOrDefault(v => J.SameCulture(J.Str(v["culture"]), c))
                          ?? J.Objects(after["variants"]).FirstOrDefault();
            var state = J.Str(variant?["state"]);
            Output.Json(new JsonObject
            {
                ["id"] = id,
                ["name"] = J.Str(variant?["name"]),
                ["culture"] = c,
                ["published"] = ContentTree.IsPublishedState(state),
                ["state"] = state,
            });
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildPublish()
    {
        var reference = RefArg();
        var cultures = new Option<string[]>("--culture", "-c")
        {
            Description = "Culture(s) to publish; repeat for several. Default: all existing cultures (or invariant). Example: --culture en-US --culture da-DK",
            AllowMultipleArgumentsPerToken = false,
        };
        var descendants = new Option<bool>("--descendants") { Description = "Also publish all descendants (document/{id}/publish-with-descendants). Example: --descendants" };
        var includeUnpublished = new Option<bool>("--include-unpublished") { Description = "With --descendants: also publish descendants that were never published. Example: --descendants --include-unpublished" };
        var cmd = new Command("publish",
            "Publish a document (and optionally its descendants). Output {id, published, cultures, descendants}.\n" +
            "Examples:\n  bellaboot drive content publish \"WWW/About us\"\n  bellaboot drive content publish WWW --descendants --include-unpublished\n  bellaboot drive content publish WWW -c en-US -c da-DK");
        cmd.Arguments.Add(reference);
        cmd.Options.Add(cultures);
        cmd.Options.Add(descendants);
        cmd.Options.Add(includeUnpublished);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var lookups = new ContentLookups(client);
            var id = await new ContentTree(client, "document").ResolveIdAsync(pr.GetValue(reference)!, ct);
            var doc = await GetDocumentAsync(client, id, ct);
            var dt = await lookups.GetByIdAsync("document-type", J.Str(doc["documentType"]?["id"])!, ct);
            var variesByCulture = J.Bool(dt["variesByCulture"]);

            var requested = (pr.GetValue(cultures) ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
            List<string?> list;
            if (!variesByCulture)
            {
                if (requested.Count > 0) Output.Info("Document type is invariant; ignoring --culture.");
                list = [null];
            }
            else if (requested.Count > 0) list = requested.Cast<string?>().ToList();
            else
            {
                list = J.Objects(doc["variants"])
                    .Where(v => J.Str(v["state"]) is not "NotCreated" && J.Str(v["culture"]) is not null)
                    .Select(v => J.Str(v["culture"])).ToList();
                if (list.Count == 0) list = [await lookups.DefaultCultureAsync(ct)];
            }

            var withDescendants = pr.GetValue(descendants);
            if (withDescendants)
            {
                var response = await client.PutAsync($"document/{id}/publish-with-descendants", new JsonObject
                {
                    ["includeUnpublishedDescendants"] = pr.GetValue(includeUnpublished),
                    ["cultures"] = new JsonArray(list.Where(x => x is not null).Select(x => (JsonNode?)x).ToArray()),
                }, ct: ct);
                var pending = await WaitForDescendantsAsync(client, id, response.Json, ct);
                if (pending is not null)
                {
                    Output.Json(new JsonObject { ["id"] = id, ["status"] = "in-progress", ["taskId"] = pending, ["descendants"] = true });
                    Output.Info($"Publishing is still running after 60s. Check: bellaboot drive api get \"document/{id}/publish-with-descendants/result/{pending}\"");
                    return ExitCodes.Ok;
                }
            }
            else
            {
                await PublishAsync(client, id, list, ct);
            }

            Output.Json(new JsonObject
            {
                ["id"] = id,
                ["published"] = true,
                ["cultures"] = new JsonArray(list.Select(x => (JsonNode?)x).ToArray()),
                ["descendants"] = withDescendants,
            });
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildUnpublish()
    {
        var reference = RefArg();
        var cultures = new Option<string[]>("--culture", "-c")
        {
            Description = "Culture(s) to unpublish; repeat for several. Default: the whole document. Example: --culture da-DK",
            AllowMultipleArgumentsPerToken = false,
        };
        var cmd = new Command("unpublish",
            "Unpublish a document (all cultures, or the given ones). Output {id, unpublished, cultures}.\n" +
            "Examples:\n  bellaboot drive content unpublish \"WWW/Old page\"\n  bellaboot drive content unpublish WWW -c da-DK");
        cmd.Arguments.Add(reference);
        cmd.Options.Add(cultures);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var id = await new ContentTree(client, "document").ResolveIdAsync(pr.GetValue(reference)!, ct);
            var requested = (pr.GetValue(cultures) ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
            JsonNode? cultureNode = requested.Count == 0 ? null : new JsonArray(requested.Select(x => (JsonNode?)x).ToArray());
            await client.PutAsync($"document/{id}/unpublish", new JsonObject { ["cultures"] = cultureNode }, ct: ct);
            Output.Json(new JsonObject { ["id"] = id, ["unpublished"] = true, ["cultures"] = cultureNode?.DeepClone() });
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildDelete()
    {
        var reference = RefArg();
        var permanent = new Option<bool>("--permanent") { Description = "Hard-delete instead of moving to the recycle bin (cannot be undone). Example: --permanent" };
        var cmd = new Command("delete",
            "Move a document to the recycle bin (default) or delete it permanently. Output {id, deleted, permanent}.\n" +
            "Examples:\n  bellaboot drive content delete \"WWW/Old page\"\n  bellaboot drive content delete 3fa85f64-5717-4562-b3fc-2c963f66afa6 --permanent");
        cmd.Arguments.Add(reference);
        cmd.Options.Add(permanent);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var id = await new ContentTree(client, "document").ResolveIdAsync(pr.GetValue(reference)!, ct);
            var hard = pr.GetValue(permanent);
            if (hard) await client.DeleteAsync($"document/{id}", ct: ct);
            else await client.PutAsync($"document/{id}/move-to-recycle-bin", null, ct: ct);
            Output.Json(new JsonObject { ["id"] = id, ["deleted"] = true, ["permanent"] = hard });
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildMove()
    {
        var reference = RefArg();
        var to = new Option<string>("--to") { Description = "New parent: GUID, name path, or \"root\". Example: --to \"WWW/Archive\"", Required = true };
        var cmd = new Command("move",
            "Move a document under a new parent (or to the root). Output {id, parentId}.\n" +
            "Examples:\n  bellaboot drive content move \"WWW/Old news\" --to \"WWW/Archive\"\n  bellaboot drive content move \"WWW/Landing\" --to root");
        cmd.Arguments.Add(reference);
        cmd.Options.Add(to);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var tree = new ContentTree(client, "document");
            var id = await tree.ResolveIdAsync(pr.GetValue(reference)!, ct);
            var target = await tree.ResolveParentAsync(pr.GetValue(to), ct);
            await client.PutAsync($"document/{id}/move", new JsonObject { ["target"] = J.RefId(target) }, ct: ct);
            Output.Json(new JsonObject { ["id"] = id, ["parentId"] = target });
            return ExitCodes.Ok;
        });
        return cmd;
    }

    // ---- helpers ----------------------------------------------------------------------------

    private static async Task<JsonObject> GetDocumentAsync(UmbracoClient client, string id, CancellationToken ct) =>
        await client.GetAsync($"document/{id}", ct: ct) as JsonObject
        ?? throw new CliException(ExitCodes.NotFound, $"Document {id} not found.");

    /// <summary>Variant doc types need a culture: --culture, else the default language. Invariant -> null.</summary>
    private static async Task<string?> EffectiveCultureAsync(ContentLookups lookups, bool variesByCulture, string? requested, CancellationToken ct)
    {
        if (!variesByCulture)
        {
            if (!string.IsNullOrWhiteSpace(requested))
                Output.Info($"Document type is invariant; --culture {requested} is only applied to culture-variant properties (none).");
            return null;
        }
        if (!string.IsNullOrWhiteSpace(requested)) return requested;
        var fallback = await lookups.DefaultCultureAsync(ct);
        Output.Info($"No --culture given; using the default language '{fallback}'.");
        return fallback;
    }

    private static Task PublishAsync(UmbracoClient client, string id, IEnumerable<string?> cultures, CancellationToken ct) =>
        client.PutAsync($"document/{id}/publish", new JsonObject
        {
            ["publishSchedules"] = new JsonArray(cultures.Select(c => (JsonNode?)new JsonObject { ["culture"] = c }).ToArray()),
        }, ct: ct);

    /// <summary>Polls publish-with-descendants (v15+ is async with a taskId). Returns the taskId if still running after 60s, else null.</summary>
    private static async Task<string?> WaitForDescendantsAsync(UmbracoClient client, string id, JsonNode? initial, CancellationToken ct)
    {
        var taskId = J.Str(initial?["taskId"]);
        if (taskId is null || J.Bool(initial?["isComplete"])) return null;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            await Task.Delay(1000, ct);
            var status = await client.GetAsync($"document/{id}/publish-with-descendants/result/{taskId}", ct: ct);
            if (J.Bool(status?["isComplete"])) return null;
        }
        return taskId;
    }

    private static async Task<JsonArray> SummarizeAll(IEnumerable<JsonObject> items, ContentLookups lookups, string? culture, CancellationToken ct)
    {
        var arr = new JsonArray();
        foreach (var item in items) arr.Add(await ContentTree.SummarizeDocumentAsync(item, lookups, culture, ct));
        return arr;
    }

    internal static void MoreNote(int count, int skip, int total)
    {
        if (skip + count < total)
            Output.Info($"Showing {count} of {total} (skip {skip}). Use --skip {skip + count} for more.");
    }
}
