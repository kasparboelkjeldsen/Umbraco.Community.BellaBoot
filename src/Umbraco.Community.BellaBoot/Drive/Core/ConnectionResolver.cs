using System.CommandLine;

namespace Umbraco.Community.BellaBoot.Drive.Core;

/// <summary>
/// Precedence per field: --url/--client-id/--client-secret flags
///   &gt; an explicit --profile
///   &gt; env UMBRACO_BASE_URL / UMBRACO_CLIENT_ID / UMBRACO_CLIENT_SECRET (same names as the Umbraco MCP server)
///   &gt; profile from env BELLADRIVE_PROFILE
///   &gt; inside a BellaBoot site project: its local MCPUSER credentials + launchSettings https URL (ProjectConnection)
///   &gt; the active profile.
/// Also reads a ".env" file in the current directory for the UMBRACO_* names if the env vars are unset.
/// That file may sit in a cloned repo, so it only ever steers the credentials it brings itself: it cannot
/// point a secret from the environment or a profile at another URL, nor turn off TLS validation for one.
/// Insecure = --insecure || profile.Insecure || host is localhost/127.0.0.1/*.local || env NODE_TLS_REJECT_UNAUTHORIZED=0.
/// Throws CliException(ExitCodes.Usage) naming what is missing and how to fix it (bellaboot drive login ...).
/// </summary>
public static class ConnectionResolver
{
    public static ConnectionSettings Resolve(ParseResult parseResult)
    {
        var dotEnv = ReadDotEnv(Path.Combine(Directory.GetCurrentDirectory(), ".env"));
        string? ProcessEnv(string name) => Clean(Environment.GetEnvironmentVariable(name));
        string? FileEnv(string name) => Clean(dotEnv.GetValueOrDefault(name));
        string? Env(string name) => ProcessEnv(name) ?? FileEnv(name);

        // --- profile -------------------------------------------------------------------
        var explicitProfile = Get(parseResult, GlobalOptions.Profile);
        var envProfile = Environment.GetEnvironmentVariable("BELLADRIVE_PROFILE");
        Profile? profile = null;
        if (!string.IsNullOrWhiteSpace(explicitProfile) || !string.IsNullOrWhiteSpace(envProfile))
        {
            var name = (!string.IsNullOrWhiteSpace(explicitProfile) ? explicitProfile : envProfile)!.Trim();
            profile = ProfileStore.Get(name);
            if (profile is null)
            {
                var source = !string.IsNullOrWhiteSpace(explicitProfile) ? "--profile" : "BELLADRIVE_PROFILE";
                var known = ProfileStore.List().Select(p => p.Name).ToList();
                throw new CliException(ExitCodes.Usage,
                    $"Profile '{name}' (from {source}) does not exist. Known profiles: {(known.Count == 0 ? "none" : string.Join(", ", known))}. " +
                    $"Create it with: bellaboot drive login --url <url> --client-id <id> --client-secret <secret> --name {name}");
            }
        }
        var project = profile is null ? ProjectConnection.Find(Directory.GetCurrentDirectory()) : null;
        // The project's credentials only belong to a local site: never send them to a remote --url / UMBRACO_BASE_URL.
        var urlOverride = Get(parseResult, GlobalOptions.Url) ?? Env("UMBRACO_BASE_URL");
        if (!string.IsNullOrWhiteSpace(urlOverride) && !IsLocalHost(new Uri(NormalizeBaseUrl(urlOverride)).Host))
            project = null;
        if (profile is null && project is null)
        {
            var active = ProfileStore.ActiveProfileName;
            if (active is not null) profile = ProfileStore.Get(active);
        }

        // Stored credentials belong to their own site. Only an explicit --profile may be combined with another URL;
        // otherwise a --url typo or a hostile .env in a cloned repo would send the secret elsewhere.
        string? withheld = null;
        if (profile is not null && string.IsNullOrWhiteSpace(explicitProfile)
            && !string.IsNullOrWhiteSpace(urlOverride) && !SameSite(urlOverride, profile.BaseUrl))
        {
            withheld = profile.Name;
            profile = null;
        }

        // --- fields --------------------------------------------------------------------
        // An explicit --profile is a deliberate choice: it beats UMBRACO_* env vars / .env
        // (otherwise running inside a site repo with a .env would silently override it).
        var profileBeatsEnv = !string.IsNullOrWhiteSpace(explicitProfile);
        (string? Value, Source From) Pick(string? flag, string envName, string? fromProfile, string? fromProject)
        {
            if (!string.IsNullOrWhiteSpace(flag)) return (flag.Trim(), Source.Flag);
            if (profileBeatsEnv && !string.IsNullOrWhiteSpace(fromProfile)) return (fromProfile.Trim(), Source.Profile);
            if (ProcessEnv(envName) is { } env) return (env, Source.Environment);
            if (FileEnv(envName) is { } file) return (file, Source.DotEnv);
            if (fromProject is not null) return (fromProject, Source.Project);
            if (!string.IsNullOrWhiteSpace(fromProfile)) return (fromProfile.Trim(), Source.Profile);
            return (null, Source.None);
        }

        var (url, urlFrom) = Pick(Get(parseResult, GlobalOptions.Url), "UMBRACO_BASE_URL", profile?.BaseUrl, project?.BaseUrl);
        var (clientId, clientIdFrom) = Pick(Get(parseResult, GlobalOptions.ClientId), "UMBRACO_CLIENT_ID", profile?.ClientId, project is null ? null : ProjectConnection.ClientId);
        var (secret, secretFrom) = Pick(Get(parseResult, GlobalOptions.ClientSecret), "UMBRACO_CLIENT_SECRET", profile?.ClientSecret, project is null ? null : ProjectConnection.ClientSecret);
        Source[] used = [urlFrom, clientIdFrom, secretFrom];
        var usedProfile = used.Contains(Source.Profile);
        var usedProject = used.Contains(Source.Project);

        if (urlFrom == Source.DotEnv && secretFrom == Source.Environment)
            throw new CliException(ExitCodes.Usage,
                "UMBRACO_BASE_URL comes from ./.env but UMBRACO_CLIENT_SECRET comes from your environment. " +
                "A .env file may not choose where that secret is sent: set UMBRACO_BASE_URL in the environment or pass --url.");

        var missing = new List<string>();
        if (url is null) missing.Add("base URL (--url or UMBRACO_BASE_URL)");
        if (clientId is null) missing.Add("client id (--client-id or UMBRACO_CLIENT_ID)");
        if (secret is null) missing.Add("client secret (--client-secret or UMBRACO_CLIENT_SECRET)");
        if (missing.Count > 0)
        {
            var hint = withheld is not null
                ? $"Profile '{withheld}' was not used because it belongs to another site. Pass --client-id and --client-secret for this one, or --profile {withheld} to use that profile's credentials here."
                : profile is null
                ? "No profile is saved/active. Save one with: bellaboot drive login --url https://localhost:44370 --client-id umbraco-back-office-<name> --client-secret <secret>"
                : $"Profile '{profile.Name}' is incomplete. Re-save it with: bellaboot drive login --name {profile.Name} --url <url> --client-id <id> --client-secret <secret>";
            throw new CliException(ExitCodes.Usage, $"Missing connection settings: {string.Join(", ", missing)}. {hint}");
        }

        var baseUrl = NormalizeBaseUrl(url!);
        var host = new Uri(baseUrl).Host;

        var insecure = Get(parseResult, GlobalOptions.Insecure)
            || profile?.Insecure == true
            || IsLocalHost(host)
            || ProcessEnv("NODE_TLS_REJECT_UNAUTHORIZED") == "0"
            || (FileEnv("NODE_TLS_REJECT_UNAUTHORIZED") == "0" && secretFrom == Source.DotEnv);

        return new ConnectionSettings(baseUrl, clientId!, secret!, insecure, usedProfile ? profile!.Name : null,
            usedProject ? Path.GetFileName(project!.Value.UmbracoDir) : null);
    }

    private enum Source { None, Flag, Profile, Environment, DotEnv, Project }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Trim, add https:// if no scheme, drop trailing slashes and a trailing "/umbraco" (pasted backoffice URL).</summary>
    internal static string NormalizeBaseUrl(string url)
    {
        var u = url.Trim();
        if (!u.Contains("://", StringComparison.Ordinal)) u = "https://" + u;
        u = u.TrimEnd('/');
        if (u.EndsWith("/umbraco", StringComparison.OrdinalIgnoreCase)) u = u[..^"/umbraco".Length].TrimEnd('/');
        if (!Uri.TryCreate(u, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new CliException(ExitCodes.Usage, $"Invalid base URL '{url}'. Expected something like https://localhost:44370");
        return u;
    }

    private static bool SameSite(string url, string storedUrl)
    {
        var a = new Uri(NormalizeBaseUrl(url));
        var b = new Uri(NormalizeBaseUrl(storedUrl));
        return (a.IsLoopback && b.IsLoopback)
            || string.Equals(a.GetLeftPart(UriPartial.Authority), b.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsLocalHost(string host)
    {
        host = host.Trim('[', ']').ToLowerInvariant();
        return host is "localhost" or "127.0.0.1" or "::1"
            || host.EndsWith(".local", StringComparison.Ordinal)
            || host.EndsWith(".localhost", StringComparison.Ordinal);
    }

    private static T? Get<T>(ParseResult parseResult, Option<T> option)
    {
        try { return parseResult.GetValue(option); }
        catch (InvalidOperationException) { return default; }
        catch (ArgumentException) { return default; }
    }

    /// <summary>Minimal .env reader: KEY=VALUE lines, '#' comments, optional "export ", surrounding quotes stripped.</summary>
    internal static Dictionary<string, string> ReadDotEnv(string path)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            if (!File.Exists(path)) return result;
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                if (line.StartsWith("export ", StringComparison.Ordinal)) line = line[7..].TrimStart();
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var key = line[..eq].Trim();
                var value = line[(eq + 1)..].Trim();
                if (value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[^1] == value[0])
                    value = value[1..^1];
                else
                {
                    var hash = value.IndexOf(" #", StringComparison.Ordinal);
                    if (hash >= 0) value = value[..hash].TrimEnd();
                }
                if (key.StartsWith("UMBRACO_", StringComparison.Ordinal) || key == "NODE_TLS_REJECT_UNAUTHORIZED")
                    result[key] = value;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return result;
    }
}
