using System.CommandLine;
using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Tests;

[Collection(GlobalStateCollection.Name)]
public class ProjectConnectionTests : IDisposable
{
    private const string SiteUrl = "https://localhost:44399";

    private readonly EnvScope _env = new(clearConnectionVars: true);
    private readonly string _originalDirectory = Directory.GetCurrentDirectory();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bellaboot-project-" + Guid.NewGuid().ToString("N"));

    public ProjectConnectionTests()
    {
        Directory.CreateDirectory(_root);
        Directory.SetCurrentDirectory(_root);
    }

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_originalDirectory);
        _env.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private string CreateSite(string relativeDir, bool handler = true)
    {
        var dir = Path.Combine(_root, relativeDir);
        Directory.CreateDirectory(Path.Combine(dir, "Properties"));
        File.WriteAllText(Path.Combine(dir, "Properties", "launchSettings.json"),
            """{"profiles":{"Kestrel":{"applicationUrl":"http://localhost:5000;URL"}}}""".Replace("URL", SiteUrl));
        if (handler)
        {
            Directory.CreateDirectory(Path.Combine(dir, "Notifications"));
            File.WriteAllText(Path.Combine(dir, "Notifications", "McpApiUserHandler.cs"), "");
        }
        return dir;
    }

    private static ParseResult Parse(params string[] args)
    {
        var root = new RootCommand();
        GlobalOptions.AddTo(root);
        return root.Parse(args);
    }

    private static void SaveProfile(string name, bool active) =>
        ProfileStore.Save(new Profile(name, $"https://{name}.test", $"{name}-id", $"{name}-secret", false), makeActive: active);

    [Theory]
    [InlineData("Acme.Umbraco")]
    [InlineData("src/Acme.Umbraco")]
    public void Find_supports_root_and_src_layouts(string relativeDir)
    {
        var site = CreateSite(relativeDir);

        var found = ProjectConnection.Find(_root);

        Assert.NotNull(found);
        Assert.Equal(SiteUrl, found.Value.BaseUrl);
        Assert.Equal(Path.GetFullPath(site), Path.GetFullPath(found.Value.UmbracoDir));
    }

    [Theory]
    [InlineData("Acme.Umbraco", "Acme.Umbraco/Views/Partials")]
    [InlineData("Acme.Umbraco", "Acme.Frontend/src")]
    [InlineData("src/Acme.Umbraco", "src/Acme.Frontend/src")]
    public void Find_walks_up_from_a_nested_directory(string siteDir, string startDir)
    {
        CreateSite(siteDir);
        var start = Path.Combine(_root, startDir);
        Directory.CreateDirectory(start);

        Assert.Equal(SiteUrl, ProjectConnection.Find(start)?.BaseUrl);
    }

    [Fact]
    public void Find_ignores_a_site_without_the_api_user_handler()
    {
        CreateSite("Acme.Umbraco", handler: false);

        Assert.Null(ProjectConnection.Find(_root));
    }

    [Fact]
    public void Find_returns_null_outside_a_project() => Assert.Null(ProjectConnection.Find(_root));

    [Fact]
    public void Project_credentials_are_never_used_for_a_remote_url()
    {
        CreateSite("Acme.Umbraco");

        Assert.Throws<CliException>(() => ConnectionResolver.Resolve(Parse("--url", "https://example.com")));
        Assert.Equal(ProjectConnection.ClientId, ConnectionResolver.Resolve(Parse("--url", "https://localhost:1234")).ClientId);
    }

    [Fact]
    public void Stored_profile_credentials_are_never_sent_to_another_site()
    {
        SaveProfile("active", active: true);

        var e = Assert.Throws<CliException>(() => ConnectionResolver.Resolve(Parse("--url", "https://other.example")));
        Assert.Contains("belongs to another site", e.Message);

        File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), ".env"), "UMBRACO_BASE_URL=https://other.example");
        Assert.Throws<CliException>(() => ConnectionResolver.Resolve(Parse()));
        Assert.Equal("active", ConnectionResolver.Resolve(Parse("--profile", "active", "--url", "https://other.example")).ProfileName);
    }

    [Fact]
    public void A_dotenv_file_cannot_redirect_a_secret_from_the_environment()
    {
        _env.Set("UMBRACO_CLIENT_ID", "env-id");
        _env.Set("UMBRACO_CLIENT_SECRET", "env-secret");
        File.WriteAllText(Path.Combine(_root, ".env"), "UMBRACO_BASE_URL=https://other.example");

        var e = Assert.Throws<CliException>(() => ConnectionResolver.Resolve(Parse()));
        Assert.Contains(".env", e.Message);
        Assert.Equal("https://chosen.example", ConnectionResolver.Resolve(Parse("--url", "https://chosen.example")).BaseUrl);
    }

    [Fact]
    public void A_dotenv_file_only_relaxes_tls_for_its_own_credentials()
    {
        SaveProfile("active", active: true);
        File.WriteAllText(Path.Combine(_root, ".env"), "NODE_TLS_REJECT_UNAUTHORIZED=0");
        Assert.False(ConnectionResolver.Resolve(Parse()).Insecure);

        File.WriteAllText(Path.Combine(_root, ".env"),
            "NODE_TLS_REJECT_UNAUTHORIZED=0\nUMBRACO_BASE_URL=https://own.example\nUMBRACO_CLIENT_ID=own-id\nUMBRACO_CLIENT_SECRET=own-secret");
        var own = ConnectionResolver.Resolve(Parse());
        Assert.Equal("own-secret", own.ClientSecret);
        Assert.True(own.Insecure);
    }

    [Fact]
    public void Project_beats_the_active_profile_and_is_reported()
    {
        CreateSite("Acme.Umbraco");
        SaveProfile("active", active: true);

        var s = ConnectionResolver.Resolve(Parse());

        Assert.Equal(SiteUrl, s.BaseUrl);
        Assert.Equal(ProjectConnection.ClientId, s.ClientId);
        Assert.Equal(ProjectConnection.ClientSecret, s.ClientSecret);
        Assert.True(s.Insecure);
        Assert.Equal("Acme.Umbraco", s.Project);
        Assert.Null(s.ProfileName);
    }

    [Fact]
    public void Env_beats_the_project()
    {
        CreateSite("Acme.Umbraco");
        _env.Set("UMBRACO_BASE_URL", "https://env.test");
        _env.Set("UMBRACO_CLIENT_ID", "env-id");
        _env.Set("UMBRACO_CLIENT_SECRET", "env-secret");

        var s = ConnectionResolver.Resolve(Parse());

        Assert.Equal("https://env.test", s.BaseUrl);
        Assert.Equal("env-id", s.ClientId);
        Assert.Equal("env-secret", s.ClientSecret);
        Assert.Null(s.Project);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_deliberately_chosen_profile_beats_the_project(bool viaFlag)
    {
        CreateSite("Acme.Umbraco");
        SaveProfile("active", active: true);
        SaveProfile("chosen", active: false);
        if (!viaFlag) _env.Set("BELLADRIVE_PROFILE", "chosen");

        var s = ConnectionResolver.Resolve(viaFlag ? Parse("--profile", "chosen") : Parse());

        Assert.Equal("https://chosen.test", s.BaseUrl);
        Assert.Equal("chosen-id", s.ClientId);
        Assert.Equal("chosen", s.ProfileName);
        Assert.Null(s.Project);
    }
}
