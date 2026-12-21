using System.CommandLine;
using System.Text.Json.Nodes;
using Umbraco.Community.BellaBoot.Drive.Commands.Content;
using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Drive.Commands;

public static class MediaCommand
{
    private const string RefHelp =
        "Media reference: a GUID or a name path in the media tree, case-insensitive (e.g. \"Images/Logos/logo.png\")";

    private static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".tif", ".tiff", ".avif", ".ico", ".jfif" };
    private static readonly HashSet<string> VideoExt = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".webm", ".ogv", ".mov", ".avi", ".mkv", ".m4v", ".wmv" };
    private static readonly HashSet<string> AudioExt = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".wav", ".ogg", ".oga", ".m4a", ".flac", ".aac", ".weba" };
    private static readonly HashSet<string> ArticleExt = new(StringComparer.OrdinalIgnoreCase)
        { ".pdf", ".doc", ".docx" };

    public static Command Build()
    {
        var command = new Command("media",
            "Browse and manage the media library using GUIDs or name paths like \"Images/Logos\".\n" +
            "Examples:\n" +
            "  bellaboot drive media root\n" +
            "  bellaboot drive media upload ./logo.png --parent \"Images/Logos\"\n" +
            "  bellaboot drive media create-folder Logos --parent Images");
        command.Subcommands.Add(BuildRoot());
        command.Subcommands.Add(BuildChildren());
        command.Subcommands.Add(BuildGet());
        command.Subcommands.Add(BuildUpload());
        command.Subcommands.Add(BuildCreateFolder());
        command.Subcommands.Add(BuildDelete());
        return command;
    }

    private static Command BuildRoot()
    {
        var take = ContentCommand.TakeOpt();
        var skip = ContentCommand.SkipOpt();
        var cmd = new Command("root",
            "List top-level media items: [{id, name, mediaType, hasChildren}].\nExample: bellaboot drive media root --take 50");
        cmd.Options.Add(take);
        cmd.Options.Add(skip);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var lookups = new ContentLookups(client);
            var (items, total) = await new ContentTree(client, "media").PageAsync(null, pr.GetValue(skip), pr.GetValue(take), ct);
            Output.Json(await SummarizeAll(items, lookups, ct));
            ContentCommand.MoreNote(items.Count, pr.GetValue(skip), total);
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildChildren()
    {
        var reference = ContentCommand.RefArg("parent", "Parent folder: GUID or media name path. Example: \"Images/Logos\"");
        var take = ContentCommand.TakeOpt();
        var skip = ContentCommand.SkipOpt();
        var cmd = new Command("children",
            "List the children of a media folder (same shape as root).\nExamples:\n  bellaboot drive media children Images\n  bellaboot drive media children \"Images/Logos\" --take 20");
        cmd.Arguments.Add(reference);
        cmd.Options.Add(take);
        cmd.Options.Add(skip);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var lookups = new ContentLookups(client);
            var tree = new ContentTree(client, "media");
            var parentId = await tree.ResolveIdAsync(pr.GetValue(reference)!, ct);
            var (items, total) = await tree.PageAsync(parentId, pr.GetValue(skip), pr.GetValue(take), ct);
            Output.Json(await SummarizeAll(items, lookups, ct));
            ContentCommand.MoreNote(items.Count, pr.GetValue(skip), total);
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildGet()
    {
        var reference = ContentCommand.RefArg(description: RefHelp);
        var cmd = new Command("get",
            "Get the full media JSON (media/{id}) plus \"mediaTypeAlias\" and \"url\" when available.\n" +
            "Examples:\n  bellaboot drive media get \"Images/logo.png\"\n  bellaboot drive media get 3fa85f64-5717-4562-b3fc-2c963f66afa6");
        cmd.Arguments.Add(reference);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var lookups = new ContentLookups(client);
            var id = await new ContentTree(client, "media").ResolveIdAsync(pr.GetValue(reference)!, ct);
            var media = await client.GetAsync($"media/{id}", ct: ct) as JsonObject
                        ?? throw new CliException(ExitCodes.NotFound, $"Media {id} not found.");
            if (await lookups.AliasOfAsync("media-type", J.Str(media["mediaType"]?["id"]), ct) is { } alias)
                media["mediaTypeAlias"] = alias;
            if (await TryGetUrlAsync(client, id, media, ct) is { } url) media["url"] = url;
            Output.Json(media);
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildUpload()
    {
        var file = new Argument<string>("file") { Description = "Local file to upload. Example: ./images/logo.png" };
        var parent = new Option<string?>("--parent") { Description = "Target folder (GUID or media name path); omit for root. Example: --parent \"Images/Logos\"" };
        var name = new Option<string?>("--name", "-n") { Description = "Media item name (default: the file name). Example: --name \"Company logo\"" };
        var type = new Option<string?>("--type", "-t")
        {
            Description = "Media type alias or GUID. Default by extension: images -> Image, .svg -> umbracoMediaVectorGraphics, " +
                          "video -> umbracoMediaVideo, audio -> umbracoMediaAudio, .pdf/.doc(x) -> umbracoMediaArticle " +
                          "(each falls back to File if the site lacks it), anything else -> File. Example: --type File",
        };
        var cmd = new Command("upload",
            "Upload a file as a media item (temporary-file upload, then POST media). Output {id, name, mediaType, url}.\n" +
            "Examples:\n  bellaboot drive media upload ./logo.png --parent Images\n  bellaboot drive media upload ./terms.pdf --name \"Terms\" --type File");
        cmd.Arguments.Add(file);
        cmd.Options.Add(parent);
        cmd.Options.Add(name);
        cmd.Options.Add(type);
        cmd.SetRunner(async (pr, ct) =>
        {
            var path = Path.GetFullPath(pr.GetValue(file)!);
            if (!File.Exists(path)) throw new CliException(ExitCodes.Usage, $"File not found: {path}");
            var mediaName = string.IsNullOrWhiteSpace(pr.GetValue(name)) ? Path.GetFileName(path) : pr.GetValue(name)!;

            using var client = UmbracoClient.FromParseResult(pr);
            var lookups = new ContentLookups(client);
            var parentId = await new ContentTree(client, "media").ResolveParentAsync(pr.GetValue(parent), ct);

            var mediaType = await ResolveUploadTypeAsync(lookups, pr.GetValue(type), Path.GetExtension(path), ct);
            var mediaTypeId = J.Str(mediaType["id"])!;
            var mediaTypeAlias = J.Str(mediaType["alias"]) ?? mediaTypeId;

            var props = await lookups.PropertiesAsync("media-type", mediaType, ct);
            var fileProp = props.FirstOrDefault(p => p.Alias.Equals("umbracoFile", StringComparison.OrdinalIgnoreCase))
                ?? throw new CliException(ExitCodes.Usage,
                    $"Media type '{mediaTypeAlias}' has no 'umbracoFile' property, so it can't hold an upload. Use --type Image or --type File.");
            var editor = await lookups.EditorAliasAsync(fileProp.DataTypeId, ct);

            // 1) temporary file
            var temporaryFileId = Guid.NewGuid().ToString();
            await client.PostMultipartAsync("temporary-file", new Dictionary<string, string> { ["Id"] = temporaryFileId }, "File", path, ct);

            // 2) media item
            JsonObject fileValue = editor == "Umbraco.ImageCropper" || (editor is null && mediaTypeAlias.Equals("Image", StringComparison.OrdinalIgnoreCase))
                ? new JsonObject
                {
                    ["temporaryFileId"] = temporaryFileId,
                    ["crops"] = new JsonArray(),
                    ["focalPoint"] = new JsonObject { ["left"] = 0.5, ["top"] = 0.5 },
                }
                : new JsonObject { ["temporaryFileId"] = temporaryFileId };

            var id = Guid.NewGuid().ToString();
            var response = await client.PostAsync("media", new JsonObject
            {
                ["id"] = id,
                ["mediaType"] = J.RefId(mediaTypeId),
                ["parent"] = J.RefId(parentId),
                ["values"] = new JsonArray(new JsonObject
                {
                    ["alias"] = fileProp.Alias,
                    ["culture"] = null,
                    ["segment"] = null,
                    ["value"] = fileValue,
                }),
                ["variants"] = new JsonArray(new JsonObject { ["culture"] = null, ["segment"] = null, ["name"] = mediaName }),
            }, ct: ct);
            id = response.CreatedId ?? id;

            var result = new JsonObject { ["id"] = id, ["name"] = mediaName, ["mediaType"] = mediaTypeAlias };
            if (await TryGetUrlAsync(client, id, null, ct) is { } url) result["url"] = url;
            Output.Json(result);
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildCreateFolder()
    {
        var name = new Argument<string>("name") { Description = "Folder name. Example: Logos" };
        var parent = new Option<string?>("--parent") { Description = "Parent folder (GUID or media name path); omit for root. Example: --parent Images" };
        var cmd = new Command("create-folder",
            "Create a media folder (media type alias \"Folder\"). Output {id, name, parentId}.\n" +
            "Examples:\n  bellaboot drive media create-folder Images\n  bellaboot drive media create-folder Logos --parent Images");
        cmd.Arguments.Add(name);
        cmd.Options.Add(parent);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var lookups = new ContentLookups(client);
            var parentId = await new ContentTree(client, "media").ResolveParentAsync(pr.GetValue(parent), ct);
            var folderType = await lookups.ResolveAsync("media-type", "Folder", ct);
            var folderName = pr.GetValue(name)!;
            var id = Guid.NewGuid().ToString();
            var response = await client.PostAsync("media", new JsonObject
            {
                ["id"] = id,
                ["mediaType"] = J.RefId(J.Str(folderType["id"])),
                ["parent"] = J.RefId(parentId),
                ["values"] = new JsonArray(),
                ["variants"] = new JsonArray(new JsonObject { ["culture"] = null, ["segment"] = null, ["name"] = folderName }),
            }, ct: ct);
            Output.Json(new JsonObject { ["id"] = response.CreatedId ?? id, ["name"] = folderName, ["parentId"] = parentId });
            return ExitCodes.Ok;
        });
        return cmd;
    }

    private static Command BuildDelete()
    {
        var reference = ContentCommand.RefArg(description: RefHelp);
        var permanent = new Option<bool>("--permanent") { Description = "Hard-delete instead of moving to the recycle bin (cannot be undone). Example: --permanent" };
        var cmd = new Command("delete",
            "Move a media item to the recycle bin (default) or delete it permanently. Output {id, deleted, permanent}.\n" +
            "Examples:\n  bellaboot drive media delete \"Images/old.png\"\n  bellaboot drive media delete 3fa85f64-5717-4562-b3fc-2c963f66afa6 --permanent");
        cmd.Arguments.Add(reference);
        cmd.Options.Add(permanent);
        cmd.SetRunner(async (pr, ct) =>
        {
            using var client = UmbracoClient.FromParseResult(pr);
            var id = await new ContentTree(client, "media").ResolveIdAsync(pr.GetValue(reference)!, ct);
            var hard = pr.GetValue(permanent);
            if (hard) await client.DeleteAsync($"media/{id}", ct: ct);
            else await client.PutAsync($"media/{id}/move-to-recycle-bin", null, ct: ct);
            Output.Json(new JsonObject { ["id"] = id, ["deleted"] = true, ["permanent"] = hard });
            return ExitCodes.Ok;
        });
        return cmd;
    }

    // ---- helpers ----------------------------------------------------------------------------

    private static async Task<JsonObject> ResolveUploadTypeAsync(ContentLookups lookups, string? explicitType, string extension, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(explicitType)) return await lookups.ResolveAsync("media-type", explicitType, ct);

        string[] candidates =
            ImageExt.Contains(extension) ? ["Image", "File"]
            : extension.Equals(".svg", StringComparison.OrdinalIgnoreCase) ? ["umbracoMediaVectorGraphics", "File"]
            : VideoExt.Contains(extension) ? ["umbracoMediaVideo", "File"]
            : AudioExt.Contains(extension) ? ["umbracoMediaAudio", "File"]
            : ArticleExt.Contains(extension) ? ["umbracoMediaArticle", "File"]
            : ["File"];

        foreach (var alias in candidates)
        {
            if (await lookups.FindByAliasAsync("media-type", alias, ct) is { } found)
            {
                if (alias != candidates[0]) Output.Info($"Media type '{candidates[0]}' not found on this site; using '{alias}'.");
                return found;
            }
        }
        return await lookups.ResolveAsync("media-type", candidates[^1], ct); // throws NotFound listing available aliases
    }

    /// <summary>Best effort: media/urls?id= (v14+), else the umbracoFile value's "src". Null if neither works.</summary>
    private static async Task<string?> TryGetUrlAsync(UmbracoClient client, string id, JsonObject? media, CancellationToken ct)
    {
        try
        {
            var urls = await client.GetAsync("media/urls", new Dictionary<string, string?> { ["id"] = id }, ct);
            foreach (var entry in J.Objects(urls is JsonObject o ? o["items"] : urls))
                foreach (var info in J.Objects(entry["urlInfos"]))
                    if (J.Str(info["url"]) is { Length: > 0 } u) return u;
        }
        catch (CliException) { /* fall through */ }

        try
        {
            media ??= await client.GetAsync($"media/{id}", ct: ct) as JsonObject;
            var file = J.Objects(media?["values"]).FirstOrDefault(v => J.Str(v["alias"]) == "umbracoFile");
            return file?["value"] is JsonObject fv ? J.Str(fv["src"]) : J.Str(file?["value"]);
        }
        catch (CliException) { return null; }
    }

    private static async Task<JsonArray> SummarizeAll(IEnumerable<JsonObject> items, ContentLookups lookups, CancellationToken ct)
    {
        var arr = new JsonArray();
        foreach (var item in items) arr.Add(await ContentTree.SummarizeMediaAsync(item, lookups, ct));
        return arr;
    }
}
