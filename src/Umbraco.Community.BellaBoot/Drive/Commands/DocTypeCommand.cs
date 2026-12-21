using System.CommandLine;
using System.Text.Json.Nodes;
using Umbraco.Community.BellaBoot.Drive.Commands.Structure;
using Umbraco.Community.BellaBoot.Drive.Core;
using static Umbraco.Community.BellaBoot.Drive.Commands.Structure.StructureLookup;

namespace Umbraco.Community.BellaBoot.Drive.Commands;

public static class DocTypeCommand
{
    /// <summary>Keys accepted by PUT document-type/{id} (UpdateDocumentTypeRequestModel).</summary>
    private static readonly string[] UpdateKeys =
    [
        "alias", "name", "description", "icon", "allowedAsRoot", "variesByCulture", "variesBySegment", "collection",
        "isElement", "allowedInLibrary", "properties", "containers", "allowedTemplates", "defaultTemplate", "cleanup",
        "allowedDocumentTypes", "compositions",
    ];

    public static Command Build()
    {
        var command = new Command("doctype",
            "Document types: list, inspect, create, edit (add properties, allowed children) and delete.\n" +
            "Doc types are addressed by alias, name or GUID.\n" +
            "Example: bellaboot drive doctype list --search blog");

        command.Subcommands.Add(BuildList());
        command.Subcommands.Add(BuildGet());
        command.Subcommands.Add(BuildCreate());
        command.Subcommands.Add(BuildUpdate());
        command.Subcommands.Add(BuildAddProperty());
        command.Subcommands.Add(BuildAllowChild());
        command.Subcommands.Add(BuildDelete());
        command.Subcommands.Add(BuildFolders());
        return command;
    }

    private static Argument<string> DocTypeArg() => new("doctype")
    {
        Description = "Document type alias, name or GUID. Example: blogPost",
    };

    // ------------------------------------------------------------------ list

    private static Command BuildList()
    {
        var search = new Option<string?>("--search", "-s")
        {
            Description = "Only doc types whose alias, name or folder contains this text (case-insensitive). Example: --search blog",
        };
        var cmd = new Command("list",
            "Flat list of all document types: [{id, alias, name, icon, isElement, folder}].\n" +
            "Example: bellaboot drive doctype list\nExample: bellaboot drive doctype list --search page --compact");
        cmd.Options.Add(search);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var text = pr.GetValue(search);
            var all = await ListDocTypesAsync(client, ct);
            var result = new JsonArray();
            foreach (var (d, folder) in all.OrderBy(a => Str(a.DocType, "alias"), StringComparer.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrEmpty(text) &&
                    !(Str(d, "alias")?.Contains(text, StringComparison.OrdinalIgnoreCase) == true
                      || Str(d, "name")?.Contains(text, StringComparison.OrdinalIgnoreCase) == true
                      || folder?.Contains(text, StringComparison.OrdinalIgnoreCase) == true))
                    continue;
                result.Add(new JsonObject
                {
                    ["id"] = Str(d, "id"),
                    ["alias"] = Str(d, "alias"),
                    ["name"] = Str(d, "name"),
                    ["icon"] = Str(d, "icon"),
                    ["isElement"] = d["isElement"]?.DeepClone(),
                    ["folder"] = folder,
                });
            }
            Output.Json(result);
            return ExitCodes.Ok;
        });
        return cmd;
    }

    // ------------------------------------------------------------------ get

    private static Command BuildGet()
    {
        var arg = DocTypeArg();
        var cmd = new Command("get",
            "Full document type JSON as returned by GET document-type/{id} (properties, containers, compositions...).\n" +
            "Example: bellaboot drive doctype get blogPost");
        cmd.Arguments.Add(arg);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            Output.Json(await GetDocTypeAsync(client, pr.GetValue(arg)!, ct));
            return ExitCodes.Ok;
        });
        return cmd;
    }

    // ------------------------------------------------------------------ create

    private static Command BuildCreate()
    {
        var body = new Option<string?>("--body", "-b")
        {
            Description = "Raw CreateDocumentTypeRequestModel JSON (inline, @file.json or - for stdin). Sent as-is; other options are ignored. " +
                          "Example: --body @blogPost.json",
        };
        var alias = new Option<string?>("--alias") { Description = "Doc type alias (camelCase). Example: --alias blogPost" };
        var name = new Option<string?>("--name") { Description = "Display name. Example: --name \"Blog Post\"" };
        var icon = new Option<string?>("--icon") { Description = "Backoffice icon (default icon-document). Example: --icon icon-newspaper" };
        var description = new Option<string?>("--description") { Description = "Description shown in the backoffice. Example: --description \"A single blog post\"" };
        var allowAtRoot = new Option<bool>("--allow-at-root") { Description = "Allow content of this type at the content root. Example: --allow-at-root" };
        var element = new Option<bool>("--element") { Description = "Create an element type (for blocks) instead of a page type. Example: --element" };
        var varyByCulture = new Option<bool>("--vary-by-culture") { Description = "Enable culture variation on the doc type. Example: --vary-by-culture" };
        var folder = new Option<string?>("--folder") { Description = "Folder to create it in: folder name, \"Parent/Child\" path or GUID. Example: --folder Pages" };
        var template = new Option<string?>("--template") { Description = "Allowed + default template: alias, name or GUID. Example: --template blogPost" };
        var compositions = new Option<string?>("--compositions")
        {
            Description = "Comma-separated compositions (alias, name or GUID). Example: --compositions seoMixin,headerMixin",
        };

        var cmd = new Command("create",
            "Create a document type. Either pass a full API body with --body, or let bellaboot drive build a minimal valid one.\n" +
            "Output: {id, alias}. Add properties afterwards with 'doctype add-property'.\n" +
            "Example: bellaboot drive doctype create --alias blogPost --name \"Blog Post\" --icon icon-newspaper --allow-at-root --template blogPost\n" +
            "Example: bellaboot drive doctype create --alias seoMixin --name SEO --element --folder Compositions\n" +
            "Example: bellaboot drive doctype create --body @doctype.json");
        foreach (var o in new Option[] { body, alias, name, icon, description, allowAtRoot, element, varyByCulture, folder, template, compositions })
            cmd.Options.Add(o);

        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            JsonObject payload;
            var raw = Inputs.ReadJson(pr.GetValue(body));
            if (raw is not null)
            {
                payload = raw as JsonObject ?? throw new CliException(ExitCodes.Usage, "--body must be a JSON object.");
            }
            else
            {
                var a = pr.GetValue(alias);
                var n = pr.GetValue(name);
                if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(n))
                    throw new CliException(ExitCodes.Usage, "Pass --alias and --name (or a full --body). Example: bellaboot drive doctype create --alias blogPost --name \"Blog Post\"");

                var compIds = new JsonArray();
                foreach (var c in SplitList(pr.GetValue(compositions)))
                    compIds.Add(new JsonObject
                    {
                        ["documentType"] = new JsonObject { ["id"] = await ResolveDocTypeIdAsync(client, c, ct) },
                        ["compositionType"] = "Composition",
                    });

                var allowedTemplates = new JsonArray();
                JsonNode? defaultTemplate = null;
                if (pr.GetValue(template) is { Length: > 0 } t)
                {
                    var tid = await ResolveTemplateIdAsync(client, t, ct);
                    allowedTemplates.Add(new JsonObject { ["id"] = tid });
                    defaultTemplate = new JsonObject { ["id"] = tid };
                }

                JsonNode? parent = null;
                if (pr.GetValue(folder) is { Length: > 0 } f)
                    parent = new JsonObject { ["id"] = await ResolveDocTypeFolderIdAsync(client, f, ct) };

                payload = new JsonObject
                {
                    ["id"] = NewId(),
                    ["alias"] = a,
                    ["name"] = n,
                    ["description"] = pr.GetValue(description) ?? "",
                    ["icon"] = pr.GetValue(icon) ?? "icon-document",
                    ["allowedAsRoot"] = pr.GetValue(allowAtRoot),
                    ["variesByCulture"] = pr.GetValue(varyByCulture),
                    ["variesBySegment"] = false,
                    ["isElement"] = pr.GetValue(element),
                    ["allowedInLibrary"] = true,
                    ["cleanup"] = new JsonObject { ["preventCleanup"] = false },
                    ["containers"] = new JsonArray(),
                    ["properties"] = new JsonArray(),
                    ["compositions"] = compIds,
                    ["allowedDocumentTypes"] = new JsonArray(),
                    ["allowedTemplates"] = allowedTemplates,
                    ["defaultTemplate"] = defaultTemplate,
                    ["collection"] = null,
                    ["parent"] = parent,
                };
            }

            var response = await client.PostAsync("document-type", payload, null, ct);
            Output.Json(new JsonObject
            {
                ["id"] = response.CreatedId ?? Str(payload, "id"),
                ["alias"] = Str(payload, "alias"),
            });
            return ExitCodes.Ok;
        });
        return cmd;
    }

    // ------------------------------------------------------------------ update

    private static Command BuildUpdate()
    {
        var arg = DocTypeArg();
        var body = new Option<string?>("--body", "-b")
        {
            Description = "UpdateDocumentTypeRequestModel JSON (inline, @file.json or -). May be partial: top-level keys are " +
                          "shallow-merged onto the current doc type. Example: --body '{\"icon\":\"icon-star\",\"allowedAsRoot\":true}'",
        };
        var cmd = new Command("update",
            "Update a document type (PUT). Partial bodies are merged onto the current definition (top-level keys replace whole values, " +
            "so sending \"properties\" replaces all properties). Output: the updated doc type.\n" +
            "Example: bellaboot drive doctype update blogPost --body '{\"name\":\"Article\"}'\n" +
            "Example: bellaboot drive doctype update blogPost --body @blogPost.json");
        cmd.Arguments.Add(arg);
        cmd.Options.Add(body);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var patch = Inputs.ReadJson(pr.GetValue(body)) as JsonObject
                        ?? throw new CliException(ExitCodes.Usage, "--body with a JSON object is required.");
            var current = await GetDocTypeAsync(client, pr.GetValue(arg)!, ct);
            var id = Str(current, "id")!;
            var merged = ToUpdateBody(current);
            foreach (var (key, value) in patch)
            {
                if (key == "id") continue;
                merged[key] = value?.DeepClone();
            }
            await client.PutAsync($"document-type/{id}", merged, null, ct);
            Output.Json(await client.GetAsync($"document-type/{id}", null, ct));
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static JsonObject ToUpdateBody(JsonObject docType)
    {
        var body = new JsonObject();
        foreach (var key in UpdateKeys)
            if (docType.TryGetPropertyValue(key, out var v))
                body[key] = v?.DeepClone();
        return body;
    }

    // ------------------------------------------------------------------ add-property

    private static Command BuildAddProperty()
    {
        var arg = DocTypeArg();
        var alias = new Option<string?>("--alias") { Description = "Property alias (camelCase). Example: --alias bodyText" };
        var name = new Option<string?>("--name") { Description = "Property label. Example: --name \"Body text\"" };
        var dataType = new Option<string?>("--datatype", "--data-type")
        {
            Description = "Data type name or GUID (see 'bellaboot drive datatype list'). Example: --datatype \"Richtext editor\"",
        };
        var tab = new Option<string?>("--tab") { Description = "Tab to put the group in (created if missing). Example: --tab Content" };
        var group = new Option<string>("--group")
        {
            Description = "Group (property container) name, created if missing. Default: Content. Example: --group SEO",
            DefaultValueFactory = _ => "Content",
        };
        var mandatory = new Option<bool>("--mandatory") { Description = "Make the property required. Example: --mandatory" };
        var description = new Option<string?>("--description") { Description = "Help text shown under the label. Example: --description \"Main article body\"" };
        var varyByCulture = new Option<bool>("--vary-by-culture")
        {
            Description = "Let the value vary per language (the doc type must also vary by culture). Example: --vary-by-culture",
        };

        var cmd = new Command("add-property",
            "Add a property to a document type. Creates the tab/group if missing, appends the property and saves (PUT).\n" +
            "Output: the new property JSON.\n" +
            "Example: bellaboot drive doctype add-property blogPost --alias bodyText --name \"Body text\" --datatype \"Richtext editor\"\n" +
            "Example: bellaboot drive doctype add-property blogPost --alias metaTitle --name \"Meta title\" --datatype Textstring --tab SEO --group Meta --mandatory");
        cmd.Arguments.Add(arg);
        foreach (var o in new Option[] { alias, name, dataType, tab, group, mandatory, description, varyByCulture })
            cmd.Options.Add(o);

        cmd.SetRunner(async (pr, ct) =>
        {
            var pAlias = pr.GetValue(alias);
            var pName = pr.GetValue(name);
            var pDataType = pr.GetValue(dataType);
            if (string.IsNullOrWhiteSpace(pAlias) || string.IsNullOrWhiteSpace(pName) || string.IsNullOrWhiteSpace(pDataType))
                throw new CliException(ExitCodes.Usage, "--alias, --name and --datatype are required. Example: bellaboot drive doctype add-property blogPost --alias bodyText --name \"Body text\" --datatype Textstring");

            using var client = UmbracoClient.FromParseResult(pr);
            var docType = await GetDocTypeAsync(client, pr.GetValue(arg)!, ct);
            var id = Str(docType, "id")!;
            var dataTypeId = await ResolveDataTypeIdAsync(client, pDataType, ct);

            var body = ToUpdateBody(docType);
            var containers = body["containers"] as JsonArray ?? new JsonArray();
            var properties = body["properties"] as JsonArray ?? new JsonArray();
            body["containers"] = containers;
            body["properties"] = properties;

            if (properties.OfType<JsonObject>().Any(p => string.Equals(Str(p, "alias"), pAlias, StringComparison.OrdinalIgnoreCase)))
                throw new CliException(ExitCodes.Usage, $"Doc type '{Str(docType, "alias")}' already has a property '{pAlias}'.");

            string? tabId = null;
            if (pr.GetValue(tab) is { Length: > 0 } tabName)
                tabId = EnsureContainer(containers, tabName, "Tab", null);
            var groupId = EnsureContainer(containers, pr.GetValue(group) ?? "Content", "Group", tabId);

            var sortOrder = properties.OfType<JsonObject>()
                .Where(p => Str(p["container"], "id") == groupId)
                .Select(p => p["sortOrder"]?.GetValue<int>() ?? 0)
                .DefaultIfEmpty(-1).Max() + 1;

            var vary = pr.GetValue(varyByCulture);
            if (vary && docType["variesByCulture"]?.GetValue<bool>() != true)
                Output.Info($"Note: doc type '{Str(docType, "alias")}' does not vary by culture, so --vary-by-culture has no effect until it does.");

            var property = new JsonObject
            {
                ["id"] = NewId(),
                ["container"] = new JsonObject { ["id"] = groupId },
                ["sortOrder"] = sortOrder,
                ["alias"] = pAlias,
                ["name"] = pName,
                ["description"] = pr.GetValue(description),
                ["dataType"] = new JsonObject { ["id"] = dataTypeId },
                ["variesByCulture"] = vary,
                ["variesBySegment"] = false,
                ["validation"] = new JsonObject
                {
                    ["mandatory"] = pr.GetValue(mandatory),
                    ["mandatoryMessage"] = null,
                    ["regEx"] = null,
                    ["regExMessage"] = null,
                },
                ["appearance"] = new JsonObject { ["labelOnTop"] = false },
            };
            properties.Add(property.DeepClone());

            await client.PutAsync($"document-type/{id}", body, null, ct);
            Output.Json(property);
            return ExitCodes.Ok;
        });
        return cmd;
    }

    /// <summary>Finds a container by name/type/parent or appends a new one. Returns its id.</summary>
    private static string EnsureContainer(JsonArray containers, string name, string type, string? parentId)
    {
        var existing = containers.OfType<JsonObject>().FirstOrDefault(c =>
            string.Equals(Str(c, "type"), type, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Str(c, "name"), name, StringComparison.OrdinalIgnoreCase)
            && Str(c["parent"], "id") == parentId);
        if (existing is not null) return Str(existing, "id")!;

        var siblings = containers.OfType<JsonObject>()
            .Where(c => string.Equals(Str(c, "type"), type, StringComparison.OrdinalIgnoreCase) && Str(c["parent"], "id") == parentId);
        var sortOrder = siblings.Select(c => c["sortOrder"]?.GetValue<int>() ?? 0).DefaultIfEmpty(-1).Max() + 1;
        var id = NewId();
        containers.Add(new JsonObject
        {
            ["id"] = id,
            ["parent"] = parentId is null ? null : new JsonObject { ["id"] = parentId },
            ["name"] = name,
            ["type"] = type,
            ["sortOrder"] = sortOrder,
        });
        Output.Info($"Created {type.ToLowerInvariant()} '{name}'.");
        return id;
    }

    // ------------------------------------------------------------------ allow-child

    private static Command BuildAllowChild()
    {
        var arg = DocTypeArg();
        var children = new Argument<string[]>("children")
        {
            Description = "One or more child doc types (alias, name or GUID) to allow under the parent. Example: blogPost newsItem",
            Arity = ArgumentArity.OneOrMore,
        };
        var cmd = new Command("allow-child",
            "Allow doc types as children of a doc type (adds to allowedDocumentTypes and saves). Already-allowed children are skipped.\n" +
            "Output: {id, alias, allowedDocumentTypes:[{id, alias}]}.\n" +
            "Example: bellaboot drive doctype allow-child blog blogPost\n" +
            "Example: bellaboot drive doctype allow-child home blog contactPage textPage");
        cmd.Arguments.Add(arg);
        cmd.Arguments.Add(children);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var docType = await GetDocTypeAsync(client, pr.GetValue(arg)!, ct);
            var id = Str(docType, "id")!;
            var body = ToUpdateBody(docType);
            var allowed = body["allowedDocumentTypes"] as JsonArray ?? new JsonArray();
            body["allowedDocumentTypes"] = allowed;

            var aliasById = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var child in pr.GetValue(children) ?? [])
            {
                var childDoc = await GetDocTypeAsync(client, child, ct);
                var childId = Str(childDoc, "id")!;
                aliasById[childId] = Str(childDoc, "alias");
                if (allowed.OfType<JsonObject>().Any(a => string.Equals(Str(a["documentType"], "id"), childId, StringComparison.OrdinalIgnoreCase)))
                {
                    Output.Info($"'{Str(childDoc, "alias")}' is already allowed.");
                    continue;
                }
                var next = allowed.OfType<JsonObject>().Select(a => a["sortOrder"]?.GetValue<int>() ?? 0).DefaultIfEmpty(-1).Max() + 1;
                allowed.Add(new JsonObject
                {
                    ["documentType"] = new JsonObject { ["id"] = childId },
                    ["sortOrder"] = next,
                });
            }

            await client.PutAsync($"document-type/{id}", body, null, ct);
            Output.Json(new JsonObject
            {
                ["id"] = id,
                ["alias"] = Str(docType, "alias"),
                ["allowedDocumentTypes"] = new JsonArray(allowed.OfType<JsonObject>().Select(a =>
                {
                    var cid = Str(a["documentType"], "id")!;
                    return (JsonNode)new JsonObject { ["id"] = cid, ["alias"] = aliasById.GetValueOrDefault(cid) };
                }).ToArray()),
            });
            return ExitCodes.Ok;
        });
        return cmd;
    }

    // ------------------------------------------------------------------ delete

    private static Command BuildDelete()
    {
        var arg = DocTypeArg();
        var cmd = new Command("delete",
            "Delete a document type (and, in Umbraco, all content of that type). Output: {deleted: id, alias}.\n" +
            "Example: bellaboot drive doctype delete oldLandingPage");
        cmd.Arguments.Add(arg);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var input = pr.GetValue(arg)!;
            string id; string? alias = null;
            if (Inputs.IsGuid(input)) id = input;
            else
            {
                var d = await GetDocTypeAsync(client, input, ct);
                id = Str(d, "id")!;
                alias = Str(d, "alias");
            }
            await client.DeleteAsync($"document-type/{id}", null, ct);
            Output.Json(new JsonObject { ["deleted"] = id, ["alias"] = alias });
            return ExitCodes.Ok;
        });
        return cmd;
    }

    // ------------------------------------------------------------------ folders

    private static Command BuildFolders()
    {
        var cmd = new Command("folders",
            "Document type folder tree: [{id, name, path, children:[...]}]. Use a name, path or id with 'doctype create --folder'.\n" +
            "Example: bellaboot drive doctype folders");
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var entries = (await WalkTreeAsync(client, "document-type", true, ct)).Where(e => e.IsFolder).ToList();
            var nodes = entries.ToDictionary(e => e.Id, e => new JsonObject
            {
                ["id"] = e.Id,
                ["name"] = e.Name,
                ["path"] = FullPath(e),
                ["children"] = new JsonArray(),
            }, StringComparer.OrdinalIgnoreCase);
            var roots = new JsonArray();
            foreach (var e in entries)
            {
                if (e.ParentId is not null && nodes.TryGetValue(e.ParentId, out var parent))
                    ((JsonArray)parent["children"]!).Add(nodes[e.Id]);
                else
                    roots.Add(nodes[e.Id]);
            }
            Output.Json(roots);
            return ExitCodes.Ok;
        });
        return cmd;
    }
}
