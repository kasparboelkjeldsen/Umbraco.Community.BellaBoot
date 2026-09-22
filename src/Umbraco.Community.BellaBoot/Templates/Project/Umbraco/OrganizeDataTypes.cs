using {name}.Umbraco.Services;
using Umbraco.Cms.Infrastructure.Migrations;

namespace {name}.Umbraco.Migrations;

public class OrganizeDataTypes(
    IMigrationContext context,
    DataTypeOrganizationService organizationService) : AsyncMigrationBase(context)
{
    protected override async Task MigrateAsync() =>
        await organizationService.OrganizeAllAsync();
}
