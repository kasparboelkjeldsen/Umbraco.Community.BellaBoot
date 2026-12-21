namespace Umbraco.Community.BellaBoot.Drive.Core;

/// <summary>
/// Zero-config connection inside a BellaBoot site project (new project / adapt): the site's
/// McpApiUserHandler provisions the MCPUSER API user with these FIXED local-only credentials on
/// every Development boot, and the https URL comes from launchSettings.json. Must stay in sync
/// with Templates/Project/McpJson.json, McpApiUserHandler.cs and GitleaksIgnore.txt.
/// </summary>
public static class ProjectConnection
{
    public const string ClientId = "umbraco-back-office-mcp-local-only";
    public const string ClientSecret = "mcp-local-dev-secret-b3ll4b00t-not-a-real-secret";

    /// <summary>Walks up from startDir; returns the first BellaBoot site's URL and its Umbraco project folder.</summary>
    public static (string BaseUrl, string UmbracoDir)? Find(string startDir)
    {
        for (var dir = new DirectoryInfo(startDir); dir is not null; dir = dir.Parent)
        {
            foreach (var umbracoDir in Candidates(dir.FullName))
            {
                if (!File.Exists(Path.Combine(umbracoDir, "Notifications", "McpApiUserHandler.cs"))) continue;
                var url = Workspace.GetInstanceHttpsUrl(umbracoDir);
                if (url is not null) return (url, umbracoDir);
            }
        }
        return null;
    }

    private static IEnumerable<string> Candidates(string dir)
    {
        IEnumerable<string> Umbraco(string parent) =>
            Directory.Exists(parent) ? Directory.EnumerateDirectories(parent, "*.Umbraco") : [];
        try
        {
            return Umbraco(dir).Concat(Umbraco(Path.Combine(dir, "src"))).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
