using System.CommandLine;
using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Tests;

[Collection(GlobalStateCollection.Name)]
public class ConnectionResolverTests : IDisposable
{
    // Clears UMBRACO_* / BELLADRIVE_PROFILE / NODE_TLS_* and points BELLADRIVE_HOME at an empty temp dir.
    private readonly EnvScope _env = new(clearConnectionVars: true);

    public void Dispose() => _env.Dispose();

    private static ParseResult Parse(params string[] args)
    {
        var root = new RootCommand();
        GlobalOptions.AddTo(root);
        return root.Parse(args);
    }

    [Fact]
    public void Flags_win_over_env_and_profile()
    {
        ProfileStore.Save(new Profile("p", "https://profile.test", "profile-id", "profile-secret", false), makeActive: true);
        _env.Set("UMBRACO_BASE_URL", "https://env.test");
        _env.Set("UMBRACO_CLIENT_ID", "env-id");
        _env.Set("UMBRACO_CLIENT_SECRET", "env-secret");

        var s = ConnectionResolver.Resolve(Parse("--url", "https://flag.test", "--client-id", "flag-id", "--client-secret", "flag-secret"));

        Assert.Equal("https://flag.test", s.BaseUrl);
        Assert.Equal("flag-id", s.ClientId);
        Assert.Equal("flag-secret", s.ClientSecret);
    }

    [Fact]
    public void Env_wins_over_profile_per_field()
    {
        ProfileStore.Save(new Profile("p", "https://profile.test", "profile-id", "profile-secret", false), makeActive: true);
        _env.Set("UMBRACO_CLIENT_ID", "env-id");

        var s = ConnectionResolver.Resolve(Parse());

        Assert.Equal("env-id", s.ClientId);                 // env beats profile
        Assert.Equal("https://profile.test", s.BaseUrl);    // nothing higher set: profile fills the gap
        Assert.Equal("profile-secret", s.ClientSecret);
        Assert.Equal("p", s.ProfileName);
    }

    [Fact]
    public void Profile_flag_selects_a_non_active_profile()
    {
        ProfileStore.Save(new Profile("a", "https://a.test", "a-id", "a-secret", false), makeActive: true);
        ProfileStore.Save(new Profile("b", "https://b.test", "b-id", "b-secret", false), makeActive: false);

        var s = ConnectionResolver.Resolve(Parse("--profile", "b"));

        Assert.Equal("https://b.test", s.BaseUrl);
        Assert.Equal("b", s.ProfileName);
    }

    [Fact]
    public void Insecure_is_automatic_for_localhost_only()
    {
        var local = ConnectionResolver.Resolve(Parse("--url", "https://localhost:44370", "--client-id", "i", "--client-secret", "s"));
        var remote = ConnectionResolver.Resolve(Parse("--url", "https://example.com", "--client-id", "i", "--client-secret", "s"));
        var forced = ConnectionResolver.Resolve(Parse("--url", "https://example.com", "--client-id", "i", "--client-secret", "s", "--insecure"));

        Assert.True(local.Insecure);
        Assert.False(remote.Insecure);
        Assert.True(forced.Insecure);
    }

    [Fact]
    public void Missing_values_are_a_usage_error()
    {
        var ex = Assert.Throws<CliException>(() => ConnectionResolver.Resolve(Parse()));

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
    }

    [Fact]
    public void Partially_missing_values_are_a_usage_error()
    {
        var ex = Assert.Throws<CliException>(() => ConnectionResolver.Resolve(Parse("--url", "https://x.test")));

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
    }
}
