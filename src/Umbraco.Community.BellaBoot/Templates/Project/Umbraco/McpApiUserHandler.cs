using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Notifications;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Services.OperationStatus;

namespace {name}.Umbraco.Notifications;

// Provisions a local-only API user ("MCPUSER") so every developer who pulls the project
// can point agents (Umbraco MCP server, bellaboot drive) at it with zero setup. The secret is
// deliberately committed: it is only ever valid on a developer machine — Development/Local
// environment AND not hosted. Umbraco Cloud's own "Development" environment runs as
// ASPNETCORE_ENVIRONMENT=Development on a public URL, so the environment name alone is not enough.
// Hardening: everywhere else this handler removes the user if it exists
// (covers dev databases that get copied to staging/production) — deleted when possible,
// disabled when Umbraco refuses (login history), credentials revoked either way.
public class McpApiUserHandler(
    IHostEnvironment hostEnvironment,
    IRuntimeState runtimeState,
    IUserService userService,
    IBackOfficeUserClientCredentialsManager clientCredentialsManager,
    ILogger<McpApiUserHandler> logger)
    : INotificationAsyncHandler<UmbracoApplicationStartedNotification>
{
    public const string ClientId = "umbraco-back-office-mcp-local-only";
    public const string ClientSecret = "mcp-local-dev-secret-b3ll4b00t-not-a-real-secret"; // gitleaks:allow — local/dev only, see .gitleaksignore

    // A dev convenience must never take the site down: on a brand-new database Umbraco's own
    // OpenIddict tables may not exist yet at this point — log, and the next boot provisions it
    public async Task HandleAsync(UmbracoApplicationStartedNotification notification, CancellationToken cancellationToken)
    {
        if (runtimeState.Level != RuntimeLevel.Run)
            return;

        try
        {
            await ProvisionAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "MCP API user provisioning skipped this boot — it is retried on the next start.");
        }
    }

    private async Task ProvisionAsync()
    {

        var isLocal = (hostEnvironment.IsDevelopment() || hostEnvironment.IsEnvironment("Local")) && !IsHosted();
        var existingUser = await clientCredentialsManager.FindUserAsync(ClientId);

        if (!isLocal)
        {
            if (existingUser is not null)
            {
                // Revoking the credentials is what actually cuts off MCP token grants — and it must
                // happen first: the revoke looks the user up by key, which fails once it is deleted
                await clientCredentialsManager.DeleteAsync(existingUser.Key, ClientId);

                var deleteStatus = await userService.DeleteAsync(Constants.Security.SuperUserKey, existingUser.Key);
                if (deleteStatus != UserOperationStatus.Success)
                    await userService.DisableAsync(Constants.Security.SuperUserKey, new HashSet<Guid> { existingUser.Key });

                logger.LogWarning("Removed local-only MCP API user (client id {ClientId}, delete: {Status}) — this is not a local machine (environment {Environment}, hosted: {Hosted}).", ClientId, deleteStatus, hostEnvironment.EnvironmentName, IsHosted());
            }
            return;
        }

        if (existingUser is not null)
            return;

        // A non-local cleanup leaves a disabled, credential-less MCPUSER behind (Umbraco
        // refuses to delete users with login history) — re-enable it rather than fail on
        // a duplicate email when the database comes back to a developer machine.
        Guid userKey;
        var orphan = userService.GetByUsername("mcpuser@example.com");
        if (orphan is not null)
        {
            await userService.EnableAsync(Constants.Security.SuperUserKey, new HashSet<Guid> { orphan.Key });
            userKey = orphan.Key;
        }
        else
        {
            var createAttempt = await userService.CreateAsync(Constants.Security.SuperUserKey, new UserCreateModel
            {
                UserName = "mcpuser@example.com",
                Name = "MCPUSER",
                Email = "mcpuser@example.com",
                Kind = UserKind.Api,
                UserGroupKeys = new HashSet<Guid> { Constants.Security.AdminGroupKey },
            }, approveUser: true);

            if (!createAttempt.Success)
            {
                logger.LogWarning("Could not create the MCP API user: {Status}", createAttempt.Status);
                return;
            }

            userKey = createAttempt.Result.CreatedUser!.Key;
        }

        var saveAttempt = await clientCredentialsManager.SaveAsync(userKey, ClientId, ClientSecret);
        if (saveAttempt.Success)
            logger.LogInformation("Provisioned local MCP API user (client id {ClientId}) — agent tools work out of the box.", ClientId);
        else
            logger.LogWarning("MCP API user created but client credentials failed: {Status}", saveAttempt.Result);
    }

    // Azure App Service (Umbraco Cloud), Azure Container Apps and Kubernetes all set these
    private static bool IsHosted() =>
        new[] { "WEBSITE_INSTANCE_ID", "WEBSITE_SITE_NAME", "CONTAINER_APP_NAME", "KUBERNETES_SERVICE_HOST" }
            .Any(name => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name)));
}
