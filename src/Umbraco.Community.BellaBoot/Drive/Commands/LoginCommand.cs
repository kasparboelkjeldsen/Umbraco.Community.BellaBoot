using System.CommandLine;
using System.Text.Json.Nodes;
using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Drive.Commands;

public static class LoginCommand
{
    public static Command Build()
    {
        var command = new Command("login",
            "Save a connection profile for an Umbraco site and make it the active one. " +
            "Needs an Umbraco API user (Settings > Users > API Users) and its client id + secret. " +
            "Unless --no-verify is given, fetches an access token and calls GET server/information to prove the credentials work. " +
            "Prints {profile, baseUrl, clientId, version, active} as JSON. " +
            "Example: bellaboot drive login --url https://localhost:44370 --client-id umbraco-back-office-bella --client-secret s3cret --name local");

        var name = new Option<string>("--name")
        {
            Description = "Profile name to save under (default: \"default\"). Saving an existing name replaces it. Example: --name staging",
            DefaultValueFactory = _ => "default"
        };
        var noVerify = new Option<bool>("--no-verify")
        {
            Description = "Save the profile without fetching a token / calling the server (use when the site is not reachable yet)"
        };
        command.Options.Add(name);
        command.Options.Add(noVerify);
        // --url, --client-id, --client-secret and --insecure/-k are global recursive options; read them via GlobalOptions.

        command.SetRunner(async (pr, ct) =>
        {
            var url = pr.GetValue(GlobalOptions.Url);
            var clientId = pr.GetValue(GlobalOptions.ClientId);
            var secret = pr.GetValue(GlobalOptions.ClientSecret);

            var missing = new List<string>();
            if (string.IsNullOrWhiteSpace(url)) missing.Add("--url");
            if (string.IsNullOrWhiteSpace(clientId)) missing.Add("--client-id");
            if (string.IsNullOrWhiteSpace(secret)) missing.Add("--client-secret");
            if (missing.Count > 0)
                throw new CliException(ExitCodes.Usage,
                    $"login requires {string.Join(", ", missing)}. Example: bellaboot drive login --url https://localhost:44370 --client-id <id> --client-secret <secret> [--name <profile>]");

            var baseUrl = NormalizeUrl(url!);
            var profileName = pr.GetValue(name);
            if (string.IsNullOrWhiteSpace(profileName)) profileName = "default";
            profileName = profileName.Trim();

            var uri = new Uri(baseUrl);
            var insecure = pr.GetValue(GlobalOptions.Insecure) || IsLocalHost(uri.Host);

            string? version = null;
            if (!pr.GetValue(noVerify))
            {
                var settings = new ConnectionSettings(baseUrl, clientId!.Trim(), secret!, insecure, profileName);
                using var client = new UmbracoClient(settings, null, pr.GetValue(GlobalOptions.Verbose));
                Output.Info($"Verifying credentials against {baseUrl} ...");
                await client.GetAccessTokenAsync(ct);
                var info = await client.GetAsync("server/information", null, ct);
                version = info?["version"]?.GetValue<string>();
            }

            ProfileStore.Save(new Profile(profileName, baseUrl, clientId!.Trim(), secret!, insecure), makeActive: true);
            // Save only auto-activates the first profile; make sure this one is active.
            ProfileStore.SetActive(profileName);

            var result = new JsonObject
            {
                ["profile"] = profileName,
                ["baseUrl"] = baseUrl,
                ["clientId"] = clientId!.Trim(),
                ["version"] = version,
                ["active"] = true,
            };
            if (pr.GetValue(noVerify)) result["verified"] = false;
            Output.Json(result);
            return ExitCodes.Ok;
        });

        return command;
    }

    internal static string NormalizeUrl(string url)
    {
        var u = url.Trim();
        if (!u.Contains("://")) u = "https://" + u;
        if (!Uri.TryCreate(u, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new CliException(ExitCodes.Usage, $"Invalid --url '{url}'. Expected something like https://localhost:44370");
        // Strip trailing slash and a pasted "/umbraco" backoffice suffix.
        var s = uri.GetLeftPart(UriPartial.Authority) + uri.AbsolutePath.TrimEnd('/');
        if (s.EndsWith("/umbraco", StringComparison.OrdinalIgnoreCase)) s = s[..^"/umbraco".Length];
        return s.TrimEnd('/');
    }

    internal static bool IsLocalHost(string host)
        => host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
           || host == "127.0.0.1" || host == "::1" || host == "[::1]"
           || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
           || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
}
