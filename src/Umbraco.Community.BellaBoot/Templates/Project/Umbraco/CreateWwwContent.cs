using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Infrastructure.Migrations;

namespace {name}.Umbraco.Migrations;

// Fixed key: on Umbraco Cloud this migration runs in every environment, and content transfers
// between them only line up when WWW is the same node everywhere.
public class CreateWwwContent(
    IMigrationContext context,
    IContentService contentService) : AsyncMigrationBase(context)
{
    public static readonly Guid WwwKey = new("0b5f1e5b-0a9a-4c4f-8e8c-1d01b2a3c4f1");

    protected override Task MigrateAsync()
    {
        var alreadyThere = contentService.GetById(WwwKey) is not null
            || contentService.GetRootContent().Any(c => c.ContentType.Alias == CreateSiteRootDocumentType.SiteRootAlias);
        if (alreadyThere)
            return Task.CompletedTask;

        var content = contentService.Create("WWW", Constants.System.Root, CreateSiteRootDocumentType.SiteRootAlias);
        content.Key = WwwKey;
        contentService.Save(content);
        contentService.Publish(content, ["*"]);
        return Task.CompletedTask;
    }
}
