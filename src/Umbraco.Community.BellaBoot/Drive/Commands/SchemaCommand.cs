using System.CommandLine;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Umbraco.Community.BellaBoot.Drive.Core;
using static Umbraco.Community.BellaBoot.Drive.Commands.Structure.StructureLookup;

namespace Umbraco.Community.BellaBoot.Drive.Commands;

public static class SchemaCommand
{
    private static readonly JsonSerializerOptions FileJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static Command Build()
    {
        var command = new Command("schema",
            "Whole-site structure snapshots for agents.\n" +
            "Example: bellaboot drive schema export --out ./umbraco-schema");
        command.Subcommands.Add(BuildExport());
        return command;
    }

    private static Command BuildExport()
    {
        var outOpt = new Option<string>("--out", "-o")
        {
            Description = "Folder to write into (created if missing; files are overwritten). Default: ./umbraco-schema. Example: --out ./schema",
            DefaultValueFactory = _ => "umbraco-schema",
        };
        var cmd = new Command("export",
            "Export the site's structure as full API objects: document-types.json, data-types.json, templates.json, " +
            "languages.json and media-types.json. Read these files to understand a site in one go.\n" +
            "stdout: {out, counts:{documentTypes, dataTypes, templates, languages, mediaTypes}}.\n" +
            "Example: bellaboot drive schema export\n" +
            "Example: bellaboot drive schema export --out ./docs/umbraco-schema --compact");
        cmd.Options.Add(outOpt);
        cmd.SetRunner(async (pr, ct) =>
        {
            var outDir = Path.GetFullPath(pr.GetValue(outOpt) ?? "umbraco-schema");
            using var client = UmbracoClient.FromParseResult(pr);

            Output.Info("Exporting document types...");
            var docTypes = await ExportTreeAsync(client, "document-type", ct);
            Output.Info("Exporting data types...");
            var dataTypes = await ExportTreeAsync(client, "data-type", ct);
            Output.Info("Exporting templates...");
            var templates = await ExportTreeAsync(client, "template", ct);
            Output.Info("Exporting media types...");
            var mediaTypes = await ExportTreeAsync(client, "media-type", ct);
            Output.Info("Exporting languages...");
            var languages = new JsonArray((await GetPagedAsync(client, "language", null, ct)).ToArray());

            Directory.CreateDirectory(outDir);
            await WriteAsync(outDir, "document-types.json", docTypes, ct);
            await WriteAsync(outDir, "data-types.json", dataTypes, ct);
            await WriteAsync(outDir, "templates.json", templates, ct);
            await WriteAsync(outDir, "languages.json", languages, ct);
            await WriteAsync(outDir, "media-types.json", mediaTypes, ct);

            Output.Json(new JsonObject
            {
                ["out"] = outDir,
                ["counts"] = new JsonObject
                {
                    ["documentTypes"] = docTypes.Count,
                    ["dataTypes"] = dataTypes.Count,
                    ["templates"] = templates.Count,
                    ["languages"] = languages.Count,
                    ["mediaTypes"] = mediaTypes.Count,
                },
            });
            return ExitCodes.Ok;
        });
        return cmd;
    }

    /// <summary>Walks tree/{entity}, fetches every non-folder item via GET {entity}/{id}, adds "folder" (folder path) when known.</summary>
    private static async Task<JsonArray> ExportTreeAsync(UmbracoClient client, string entity, CancellationToken ct)
    {
        var entries = (await WalkTreeAsync(client, entity, false, ct)).Where(e => !e.IsFolder).ToList();
        var full = await FetchAllAsync(client, entity, entries.Select(e => e.Id).ToList(), ct);
        var folderById = entries.ToDictionary(e => e.Id, e => e.FolderPath, StringComparer.OrdinalIgnoreCase);
        foreach (var item in full)
        {
            var folder = folderById.GetValueOrDefault(Str(item, "id") ?? "");
            if (folder is not null && !item.ContainsKey("folder")) item["folder"] = folder;
        }
        return new JsonArray(full.Select(f => (JsonNode)f).ToArray());
    }

    private static Task WriteAsync(string dir, string file, JsonNode node, CancellationToken ct)
        => File.WriteAllTextAsync(Path.Combine(dir, file), node.ToJsonString(FileJson), ct);
}
