using System.Text.Json;

namespace Umbraco.Community.BellaBoot.Drive.Core;

/// <summary>
/// Profiles persisted at {ConfigDir}/profiles.json:
/// { "active": "name", "profiles": [ { name, baseUrl, clientId, clientSecret, insecure } ] }.
/// ConfigDir = BELLADRIVE_HOME env var, else %USERPROFILE%/.belladrive.
/// </summary>
public static class ProfileStore
{
    private sealed class ProfilesFile
    {
        public string? Active { get; set; }
        public List<Profile> Profiles { get; set; } = [];
    }

    public static string ConfigDir
    {
        get
        {
            var home = Environment.GetEnvironmentVariable("BELLADRIVE_HOME");
            if (!string.IsNullOrWhiteSpace(home)) return home.Trim();
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".belladrive");
        }
    }

    private static string FilePath => Path.Combine(ConfigDir, "profiles.json");

    public static string? ActiveProfileName
    {
        get
        {
            var file = Load();
            if (string.IsNullOrEmpty(file.Active)) return null;
            // normalise to the stored casing; drop a dangling pointer
            return file.Profiles.FirstOrDefault(p => Same(p.Name, file.Active))?.Name;
        }
    }

    public static IReadOnlyList<Profile> List() => Load().Profiles;

    public static Profile? Get(string name) => Load().Profiles.FirstOrDefault(p => Same(p.Name, name));

    /// <summary>Insert or replace by name (case-insensitive). The first profile saved becomes active automatically.</summary>
    public static void Save(Profile profile, bool makeActive)
    {
        if (string.IsNullOrWhiteSpace(profile.Name))
            throw new CliException(ExitCodes.Usage, "Profile name must not be empty.");

        var file = Load();
        var index = file.Profiles.FindIndex(p => Same(p.Name, profile.Name));
        if (index >= 0) file.Profiles[index] = profile;
        else file.Profiles.Add(profile);

        var activeValid = !string.IsNullOrEmpty(file.Active) && file.Profiles.Any(p => Same(p.Name, file.Active));
        if (makeActive || !activeValid) file.Active = profile.Name;
        Write(file);
    }

    public static bool Remove(string name)
    {
        var file = Load();
        var removed = file.Profiles.RemoveAll(p => Same(p.Name, name)) > 0;
        if (!removed) return false;
        if (Same(file.Active, name)) file.Active = file.Profiles.Count == 1 ? file.Profiles[0].Name : null;
        Write(file);
        return true;
    }

    /// <summary>Throws CliException(Usage) if the profile does not exist.</summary>
    public static void SetActive(string name)
    {
        var file = Load();
        var profile = file.Profiles.FirstOrDefault(p => Same(p.Name, name));
        if (profile is null)
        {
            var known = file.Profiles.Count == 0 ? "none saved yet — run bellaboot drive login" : string.Join(", ", file.Profiles.Select(p => p.Name));
            throw new CliException(ExitCodes.Usage, $"Profile '{name}' does not exist (known profiles: {known}).");
        }
        file.Active = profile.Name;
        Write(file);
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static ProfilesFile Load()
    {
        var path = FilePath;
        if (!File.Exists(path)) return new ProfilesFile();
        PrivateFile.Restrict(path);
        try
        {
            var text = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(text)) return new ProfilesFile();
            var file = JsonSerializer.Deserialize<ProfilesFile>(text, JsonDefaults.Options) ?? new ProfilesFile();
            file.Profiles ??= [];
            file.Profiles.RemoveAll(p => p is null || string.IsNullOrWhiteSpace(p.Name));
            return file;
        }
        catch (JsonException e)
        {
            throw new CliException(ExitCodes.Usage, $"Could not read {path}: {e.Message}. Fix or delete the file.");
        }
    }

    private static void Write(ProfilesFile file)
    {
        PrivateFile.CreateDirectory(ConfigDir);
        var path = FilePath;
        var tmp = path + ".tmp";
        PrivateFile.WriteAllText(tmp, JsonSerializer.Serialize(file, JsonDefaults.Indented));
        File.Move(tmp, path, overwrite: true);
    }
}
