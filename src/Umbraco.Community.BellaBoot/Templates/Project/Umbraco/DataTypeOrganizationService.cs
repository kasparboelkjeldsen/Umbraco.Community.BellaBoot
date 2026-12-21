using System.Security.Cryptography;
using System.Text;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Services;

namespace {name}.Umbraco.Services;

// Commandment 3: a custom data type can never be at the root of the data type folder.
// Built-in data types are grouped under /Umbraco/<editorAlias>, custom ones under /Custom/<editorAlias>.
//
// Folder keys are derived from the folder path, never random: every developer database (uSync) and
// every Umbraco Cloud environment (Deploy) must create the SAME folder for the same path, or the
// schema files collide (Deploy: ParentNotFound / DuplicateName; uSync: duplicate folders per dev).
public class DataTypeOrganizationService(
    IDataTypeService dataTypeService,
    IDataTypeContainerService containerService)
{
    private const string CustomFolderName = "Custom";
    private const string BuiltInFolderName = "Umbraco";
    private const string KeyNamespace = "{name}.DataTypeFolder";

    public async Task<int> OrganizeAllAsync()
    {
        var all = await dataTypeService.GetAllAsync();
        var organized = 0;
        foreach (var dataType in all.Where(dt => dt.ParentId == -1))
        {
            if (await OrganizeAsync(dataType))
                organized++;
        }

        return organized;
    }

    public async Task<bool> OrganizeAsync(IDataType dataType)
    {
        if (dataType.ParentId != -1)
            return false;

        var rootName = dataType.Id < 0 ? BuiltInFolderName : CustomFolderName;
        var folderKey = await EnsureFolderPathAsync([rootName, dataType.EditorAlias]);
        await dataTypeService.MoveAsync(dataType, folderKey, Constants.Security.SuperUserKey);
        return true;
    }

    private async Task<Guid> EnsureFolderPathAsync(string[] segments)
    {
        var containers = (await containerService.GetAllAsync()).ToList();
        var parentId = -1;
        Guid? parentKey = null;
        var path = string.Empty;

        foreach (var segment in segments)
        {
            path = path.Length == 0 ? segment : $"{path}/{segment}";
            var folderKey = DeriveFolderKey(path);

            // Reuse by derived key first, then by name: a second same-named folder under the same
            // parent is exactly what makes Deploy fail with DuplicateName
            var container = containers.FirstOrDefault(c => c.Key == folderKey)
                ?? containers.FirstOrDefault(c =>
                    c.ParentId == parentId &&
                    string.Equals(c.Name, segment, StringComparison.OrdinalIgnoreCase));

            if (container is null)
            {
                var attempt = await containerService.CreateAsync(folderKey, segment, parentKey, Constants.Security.SuperUserKey);
                if (!attempt.Success)
                    throw new InvalidOperationException($"Failed to create data type folder '{path}': {attempt.Status}");
                container = attempt.Result!;
                containers.Add(container);
            }

            parentId = container.Id;
            parentKey = container.Key;
        }

        return parentKey!.Value;
    }

    // Name-based (RFC 4122 v5-style) key: SHA-256 of namespace + path, version and variant bits set
    public static Guid DeriveFolderKey(string path)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{KeyNamespace}:{path}"));
        var bytes = hash[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }
}
