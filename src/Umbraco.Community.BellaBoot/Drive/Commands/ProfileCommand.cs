using System.CommandLine;
using System.Text.Json.Nodes;
using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Drive.Commands;

public static class ProfileCommand
{
    public static Command Build()
    {
        var command = new Command("profile",
            "Manage saved connection profiles (stored in ~/.belladrive/profiles.json). Secrets are never printed. " +
            "Subcommands: list, show [name], use <name>, remove <name>. Create profiles with 'bellaboot drive login'.");

        // list
        var list = new Command("list", "List saved profiles as [{name, baseUrl, clientId, insecure, active}]. Example: bellaboot drive profile list");
        list.SetRunner((pr, ct) =>
        {
            var active = ProfileStore.ActiveProfileName;
            var arr = new JsonArray();
            foreach (var p in ProfileStore.List())
                arr.Add(ToJson(p, IsActive(p.Name, active)));
            Output.Json(arr);
            return Task.FromResult(ExitCodes.Ok);
        });
        command.Subcommands.Add(list);

        // show
        var showName = new Argument<string?>("name")
        {
            Description = "Profile name (default: --profile, else the active profile)",
            Arity = ArgumentArity.ZeroOrOne
        };
        var show = new Command("show", "Show one profile (secret masked as \"abcd…\"). Example: bellaboot drive profile show staging");
        show.Arguments.Add(showName);
        show.SetRunner((pr, ct) =>
        {
            var active = ProfileStore.ActiveProfileName;
            var n = pr.GetValue(showName) ?? pr.GetValue(GlobalOptions.Profile) ?? active;
            if (string.IsNullOrWhiteSpace(n))
                throw new CliException(ExitCodes.NotFound, "No active profile. Run: bellaboot drive login --url <url> --client-id <id> --client-secret <secret>");
            var p = ProfileStore.Get(n) ?? throw new CliException(ExitCodes.NotFound, $"Profile '{n}' not found. Run: bellaboot drive profile list");
            Output.Json(ToJson(p, IsActive(p.Name, active)));
            return Task.FromResult(ExitCodes.Ok);
        });
        command.Subcommands.Add(show);

        // use
        var useName = new Argument<string>("name") { Description = "Profile to make active. Example: bellaboot drive profile use staging" };
        var use = new Command("use", "Make a saved profile the active one (used when --profile is not given). Prints the profile.");
        use.Arguments.Add(useName);
        use.SetRunner((pr, ct) =>
        {
            var n = pr.GetValue(useName)!;
            var p = ProfileStore.Get(n) ?? throw new CliException(ExitCodes.Usage, $"Profile '{n}' not found. Run: bellaboot drive profile list");
            ProfileStore.SetActive(p.Name);
            Output.Json(ToJson(p, true));
            return Task.FromResult(ExitCodes.Ok);
        });
        command.Subcommands.Add(use);

        // remove
        var rmName = new Argument<string>("name") { Description = "Profile to delete. Example: bellaboot drive profile remove staging" };
        var remove = new Command("remove", "Delete a saved profile. Prints {removed, name}.");
        remove.Arguments.Add(rmName);
        remove.SetRunner((pr, ct) =>
        {
            var n = pr.GetValue(rmName)!;
            if (!ProfileStore.Remove(n))
                throw new CliException(ExitCodes.NotFound, $"Profile '{n}' not found. Run: bellaboot drive profile list");
            Output.Json(new JsonObject { ["removed"] = true, ["name"] = n });
            return Task.FromResult(ExitCodes.Ok);
        });
        command.Subcommands.Add(remove);

        return command;
    }

    private static bool IsActive(string name, string? active)
        => active != null && string.Equals(name, active, StringComparison.OrdinalIgnoreCase);

    internal static string Mask(string? secret)
        => string.IsNullOrEmpty(secret) ? "" : (secret.Length <= 4 ? "" : secret[..4]) + "…";

    private static JsonObject ToJson(Profile p, bool active) => new()
    {
        ["name"] = p.Name,
        ["baseUrl"] = p.BaseUrl,
        ["clientId"] = p.ClientId,
        ["clientSecret"] = Mask(p.ClientSecret),
        ["insecure"] = p.Insecure,
        ["active"] = active,
    };
}
