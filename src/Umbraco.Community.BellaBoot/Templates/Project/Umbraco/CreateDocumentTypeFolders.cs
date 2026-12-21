using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Infrastructure.Migrations;

namespace {name}.Umbraco.Migrations;

// Commandment 2: there are 6 document types — sort them into 6 folders.
// Fixed keys, so every developer database (uSync) and every Umbraco Cloud environment (Deploy)
// ends up with the same folders; an existing same-named root folder is reused, never duplicated.
public class CreateDocumentTypeFolders(
    IMigrationContext context,
    IContentTypeContainerService containerService) : AsyncMigrationBase(context)
{
    public static readonly Guid PagesKey = new("0b5f1e5b-0a9a-4c4f-8e8c-1d01b2a3c4d1");
    public static readonly Guid BlocksKey = new("0b5f1e5b-0a9a-4c4f-8e8c-1d01b2a3c4d2");
    public static readonly Guid CompositionsKey = new("0b5f1e5b-0a9a-4c4f-8e8c-1d01b2a3c4d3");
    public static readonly Guid DataKey = new("0b5f1e5b-0a9a-4c4f-8e8c-1d01b2a3c4d4");
    public static readonly Guid RepositoriesKey = new("0b5f1e5b-0a9a-4c4f-8e8c-1d01b2a3c4d5");
    public static readonly Guid RepositoryItemsKey = new("0b5f1e5b-0a9a-4c4f-8e8c-1d01b2a3c4d6");

    public const string RepositoriesName = "Repositories";

    private static readonly (Guid Key, string Name)[] Folders =
    [
        (PagesKey, "Pages"),
        (BlocksKey, "Blocks"),
        (CompositionsKey, "Compositions"),
        (DataKey, "Data"),
        (RepositoriesKey, RepositoriesName),
        (RepositoryItemsKey, "Repository Items"),
    ];

    protected override async Task MigrateAsync()
    {
        foreach (var (key, name) in Folders)
        {
            if (await FindAsync(containerService, key, name) is not null)
                continue;

            var attempt = await containerService.CreateAsync(key, name, null, Constants.Security.SuperUserKey);
            if (!attempt.Success)
                throw new InvalidOperationException($"Failed to create document type folder '{name}': {attempt.Status}");
        }
    }

    // The folder's actual key: ours, or that of a same-named root folder created elsewhere first
    public static async Task<Guid?> FindAsync(IContentTypeContainerService containerService, Guid key, string name)
    {
        if (await containerService.GetAsync(key) is not null)
            return key;

        var sameName = await containerService.GetAsync(name, 1);
        return sameName.FirstOrDefault()?.Key;
    }
}
