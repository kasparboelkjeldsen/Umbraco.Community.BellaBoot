using Umbraco.Cms.Core.Packaging;

namespace {name}.Umbraco.Migrations;

public class ProjectMigrationPlan : PackageMigrationPlan
{
    public ProjectMigrationPlan() : base("{name}") { }

    protected override void DefinePlan()
    {
        From(string.Empty)
            .To<CreateDocumentTypeFolders>("{namelower}-v1-document-type-folders")
            .To<CreateSiteRootDocumentType>("{namelower}-v2-site-root-document-type")
            .To<CreateWwwContent>("{namelower}-v3-www-content")
            .To<OrganizeDataTypes>("{namelower}-v4-organize-data-types");
    }
}
