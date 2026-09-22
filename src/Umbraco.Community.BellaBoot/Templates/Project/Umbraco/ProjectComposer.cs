using Microsoft.Extensions.DependencyInjection;
using {name}.Umbraco.Migrations;
using {name}.Umbraco.Notifications;
using {name}.Umbraco.Services;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.Notifications;

namespace {name}.Umbraco.Composers;

public class ProjectComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder)
    {
        // Transient: migrations are resolved from the root provider, where scoped services fail
        builder.Services.AddTransient<DataTypeOrganizationService>();

        builder.AddNotificationAsyncHandler<DataTypeSavedNotification, DataTypeSavedHandler>();
        builder.AddNotificationAsyncHandler<UmbracoApplicationStartedNotification, McpApiUserHandler>();

        builder.PackageMigrationPlans()
            .Add<ProjectMigrationPlan>();
    }
}
