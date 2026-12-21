using System.CommandLine;
using System.Text.Json.Nodes;
using Umbraco.Community.BellaBoot.Drive.Core;
using static Umbraco.Community.BellaBoot.Drive.Commands.Structure.StructureLookup;

namespace Umbraco.Community.BellaBoot.Drive.Commands;

public static class DataTypeCommand
{
    public static Command Build()
    {
        var command = new Command("datatype",
            "Data types (configured property editors): list, inspect, create, delete, and list editors in use.\n" +
            "Data types are addressed by name or GUID.\n" +
            "Example: bellaboot drive datatype list --search text");

        command.Subcommands.Add(BuildList());
        command.Subcommands.Add(BuildGet());
        command.Subcommands.Add(BuildCreate());
        command.Subcommands.Add(BuildDelete());
        command.Subcommands.Add(BuildEditors());
        return command;
    }

    private static Argument<string> DataTypeArg() => new("datatype")
    {
        Description = "Data type name or GUID. Example: \"Richtext editor\"",
    };

    private static Command BuildList()
    {
        var search = new Option<string?>("--search", "-s")
        {
            Description = "Only data types whose name, editor alias or folder contains this text (case-insensitive). Example: --search picker",
        };
        var editor = new Option<string?>("--editor", "-e")
        {
            Description = "Only data types using this editorAlias or editorUiAlias (exact, case-insensitive). Example: --editor Umbraco.BlockList",
        };
        var cmd = new Command("list",
            "Flat list of data types: [{id, name, editorAlias, editorUiAlias, folder}].\n" +
            "Example: bellaboot drive datatype list\n" +
            "Example: bellaboot drive datatype list --editor Umbraco.TextBox");
        cmd.Options.Add(search);
        cmd.Options.Add(editor);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var text = pr.GetValue(search);
            var ed = pr.GetValue(editor);
            var all = await ListDataTypesAsync(client, ct);
            var result = new JsonArray();
            foreach (var d in all.OrderBy(d => Str(d, "name"), StringComparer.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrEmpty(ed)
                    && !string.Equals(Str(d, "editorAlias"), ed, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(Str(d, "editorUiAlias"), ed, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!string.IsNullOrEmpty(text)
                    && !new[] { Str(d, "name"), Str(d, "editorAlias"), Str(d, "editorUiAlias"), Str(d, "folder") }
                        .Any(v => v?.Contains(text, StringComparison.OrdinalIgnoreCase) == true))
                    continue;
                result.Add(d);
            }
            Output.Json(result);
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildGet()
    {
        var arg = DataTypeArg();
        var cmd = new Command("get",
            "Full data type JSON (editorAlias, editorUiAlias, configuration values) as returned by GET data-type/{id}.\n" +
            "Example: bellaboot drive datatype get Textstring");
        cmd.Arguments.Add(arg);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var id = await ResolveDataTypeIdAsync(client, pr.GetValue(arg)!, ct);
            Output.Json(await client.GetAsync($"data-type/{id}", null, ct));
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildCreate()
    {
        var body = new Option<string?>("--body", "-b")
        {
            Description = "CreateDataTypeRequestModel JSON (inline, @file.json or - for stdin): {name, editorAlias, editorUiAlias, values:[{alias, value}], parent?}. " +
                          "Example: --body '{\"name\":\"Short text\",\"editorAlias\":\"Umbraco.TextBox\",\"editorUiAlias\":\"Umb.PropertyEditorUi.TextBox\",\"values\":[{\"alias\":\"maxChars\",\"value\":80}]}'",
        };
        var cmd = new Command("create",
            "Create a data type from a raw API body. Tip: 'bellaboot drive datatype get <similar>' shows a working body to copy. Output: {id, name}.\n" +
            "Example: bellaboot drive datatype create --body @short-text.json");
        cmd.Options.Add(body);
        cmd.SetRunner(async (pr, ct) =>
        {
            var payload = Inputs.ReadJson(pr.GetValue(body)) as JsonObject
                          ?? throw new CliException(ExitCodes.Usage, "--body with a JSON object is required. Example: bellaboot drive datatype create --body @datatype.json");
            payload["values"] ??= new JsonArray();
            if (Str(payload, "id") is null) payload["id"] = NewId();
            using var client = UmbracoClient.FromParseResult(pr);
            var response = await client.PostAsync("data-type", payload, null, ct);
            Output.Json(new JsonObject { ["id"] = response.CreatedId ?? Str(payload, "id"), ["name"] = Str(payload, "name") });
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildDelete()
    {
        var arg = DataTypeArg();
        var cmd = new Command("delete",
            "Delete a data type. Fails if it is in use by a doc type property. Output: {deleted: id}.\n" +
            "Example: bellaboot drive datatype delete \"Short text\"");
        cmd.Arguments.Add(arg);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var id = await ResolveDataTypeIdAsync(client, pr.GetValue(arg)!, ct);
            await client.DeleteAsync($"data-type/{id}", null, ct);
            Output.Json(new JsonObject { ["deleted"] = id });
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildEditors()
    {
        var cmd = new Command("editors",
            "Distinct property editors in use: [{editorAlias, editorUiAlias, count, dataTypes:[names]}]. " +
            "Handy for writing a datatype create body.\n" +
            "Example: bellaboot drive datatype editors");
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var all = await ListDataTypesAsync(client, ct);
            var result = new JsonArray(all
                .GroupBy(d => (Str(d, "editorAlias") ?? "", Str(d, "editorUiAlias") ?? ""))
                .OrderBy(g => g.Key.Item1, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Key.Item2, StringComparer.OrdinalIgnoreCase)
                .Select(g => (JsonNode)new JsonObject
                {
                    ["editorAlias"] = g.Key.Item1,
                    ["editorUiAlias"] = g.Key.Item2,
                    ["count"] = g.Count(),
                    ["dataTypes"] = new JsonArray(g.Select(d => (JsonNode?)Str(d, "name")).ToArray()),
                }).ToArray());
            Output.Json(result);
            return ExitCodes.Ok;
        });
        return cmd;
    }
}
