using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Tests;

public class PrivateFileTests
{
    [Fact]
    public void Secrets_are_written_for_the_owner_only()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bellaboot-private-" + Guid.NewGuid().ToString("N"));
        try
        {
            PrivateFile.CreateDirectory(dir);
            var file = Path.Combine(dir, "secret.json");
            PrivateFile.WriteAllText(file, "æøå");
            Assert.Equal("æøå", File.ReadAllText(file));
            if (OperatingSystem.IsWindows()) return;
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(dir));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}

[Collection(GlobalStateCollection.Name)]
public class ProfileStoreTests : IDisposable
{
    private readonly EnvScope _env = new();

    public void Dispose() => _env.Dispose();

    private static Profile P(string name, string url = "https://a.test") => new(name, url, "id", "secret", false);

    [Fact]
    public void ConfigDir_honours_BELLADRIVE_HOME() => Assert.Equal(_env.Home, ProfileStore.ConfigDir);

    [Fact]
    public void Empty_store_lists_nothing()
    {
        Assert.Empty(ProfileStore.List());
        Assert.Null(ProfileStore.ActiveProfileName);
    }

    [Fact]
    public void First_saved_profile_becomes_active()
    {
        ProfileStore.Save(P("dev"), makeActive: false);
        ProfileStore.Save(P("prod"), makeActive: false);

        Assert.Equal("dev", ProfileStore.ActiveProfileName);
        Assert.Equal(2, ProfileStore.List().Count);
    }

    [Fact]
    public void Save_replaces_by_name_case_insensitively_and_Get_finds_it()
    {
        ProfileStore.Save(P("dev", "https://old.test"), makeActive: false);
        ProfileStore.Save(P("DEV", "https://new.test"), makeActive: false);

        Assert.Single(ProfileStore.List());
        Assert.Equal("https://new.test", ProfileStore.Get("dev")!.BaseUrl);
        Assert.Null(ProfileStore.Get("missing"));
    }

    [Fact]
    public void SetActive_switches_and_unknown_name_throws()
    {
        ProfileStore.Save(P("dev"), makeActive: false);
        ProfileStore.Save(P("prod"), makeActive: false);

        ProfileStore.SetActive("prod");
        Assert.Equal("prod", ProfileStore.ActiveProfileName);

        var ex = Assert.Throws<CliException>(() => ProfileStore.SetActive("nope"));
        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
    }

    [Fact]
    public void Save_with_makeActive_activates_the_profile()
    {
        ProfileStore.Save(P("dev"), makeActive: false);
        ProfileStore.Save(P("prod"), makeActive: true);

        Assert.Equal("prod", ProfileStore.ActiveProfileName);
    }

    [Fact]
    public void Remove_deletes_profile_and_reports_whether_it_existed()
    {
        ProfileStore.Save(P("dev"), makeActive: false);

        Assert.True(ProfileStore.Remove("dev"));
        Assert.False(ProfileStore.Remove("dev"));
        Assert.Empty(ProfileStore.List());
    }
}
