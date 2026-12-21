using System.CommandLine;

namespace Umbraco.Community.BellaBoot.Drive.Core;

/// <summary>Recursive options available on every command. Read them via parseResult.GetValue(GlobalOptions.X).</summary>
public static class GlobalOptions
{
    public static readonly Option<string?> Profile = new("--profile", "-p")
    { Description = "Saved connection profile to use (default: active profile)", Recursive = true };

    public static readonly Option<string?> Url = new("--url")
    { Description = "Umbraco site base URL (overrides profile / UMBRACO_BASE_URL)", Recursive = true };

    public static readonly Option<string?> ClientId = new("--client-id")
    { Description = "API user client id (overrides profile / UMBRACO_CLIENT_ID)", Recursive = true };

    public static readonly Option<string?> ClientSecret = new("--client-secret")
    { Description = "API user client secret (overrides profile / UMBRACO_CLIENT_SECRET)", Recursive = true };

    public static readonly Option<bool> Insecure = new("--insecure", "-k")
    { Description = "Skip TLS certificate validation (automatic for localhost)", Recursive = true };

    public static readonly Option<bool> Compact = new("--compact")
    { Description = "Print JSON on one line instead of indented", Recursive = true };

    public static readonly Option<bool> Verbose = new("--verbose", "-v")
    { Description = "Log HTTP requests/responses to stderr", Recursive = true };

    public static void AddTo(Command root)
    {
        root.Options.Add(Profile);
        root.Options.Add(Url);
        root.Options.Add(ClientId);
        root.Options.Add(ClientSecret);
        root.Options.Add(Insecure);
        root.Options.Add(Compact);
        root.Options.Add(Verbose);
    }
}
