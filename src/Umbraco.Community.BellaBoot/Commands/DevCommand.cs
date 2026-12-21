using System.CommandLine;
using System.Text.Json.Nodes;
using Spectre.Console;

namespace Umbraco.Community.BellaBoot.Commands;

// Retired: agents run Umbraco and the watchers themselves. Kept hidden so older AGENTS.md
// files that still say "bellaboot dev" get the exact commands instead of a parse error.
public static class DevCommand
{
    public static Command Build()
    {
        var versionArg = new Argument<string?>("version") { Arity = ArgumentArity.ZeroOrOne };
        var outputOpt = new Option<string?>("--output", "-o");

        var command = new Command("dev", "Retired — prints how to run the package's Umbraco instance and extension watcher")
        {
            Hidden = true,
            TreatUnmatchedTokensAsErrors = false,
        };
        command.Arguments.Add(versionArg);
        command.Options.Add(outputOpt);

        command.SetAction(parseResult =>
        {
            AnsiConsole.Profile.Width = 4096;
            var targetDir = Workspace.ResolveTargetDir(parseResult.GetValue(outputOpt));
            var extensionDir = Workspace.FindExtensionDir(targetDir);
            var backendCsproj = Workspace.FindBackendCsproj(targetDir);

            AnsiConsole.MarkupLine("[yellow]bellaboot dev has been retired[/] — start Umbraco and the extension watcher directly (in the background, as long-running processes):");
            AnsiConsole.WriteLine();

            if (extensionDir is null && backendCsproj is null)
            {
                foreach (var line in Instructions("<Package>", "<package>", "<version>", hasExtension: true, watchScript: "watch"))
                    AnsiConsole.WriteLine(line);
                return 1;
            }

            var packageName = backendCsproj is not null
                ? Workspace.ReadPackageId(backendCsproj)
                : Path.GetFileName(extensionDir!).Replace(".Extension", "");
            var instances = Workspace.ListInstances(Path.Combine(targetDir, "Umbraco"));
            var requested = parseResult.GetValue(versionArg);
            var version = requested is not null && instances.Contains(requested) ? requested
                : instances.FirstOrDefault() ?? "<version>";

            foreach (var line in Instructions(packageName, packageName.ToLowerInvariant(), version, extensionDir is not null, WatchScript(extensionDir)))
                AnsiConsole.WriteLine(line);
            if (instances.Count == 0)
                AnsiConsole.WriteLine("No Umbraco/ instance exists yet — run `bellaboot target` first.");
            else if (instances.Count > 1)
                AnsiConsole.WriteLine($"Instances available: {string.Join(", ", instances)} (pass one as `bellaboot dev <version>` to fill it in).");
            return 1;
        });

        return command;
    }

    private static string WatchScript(string? extensionDir)
    {
        if (extensionDir is null) return "watch";
        try
        {
            var scripts = JsonNode.Parse(File.ReadAllText(Path.Combine(extensionDir, "package.json")))?["scripts"]?.AsObject();
            return scripts is not null && !scripts.ContainsKey("watch") && scripts.ContainsKey("dev") ? "dev" : "watch";
        }
        catch
        {
            return "watch";
        }
    }

    private static IEnumerable<string> Instructions(string name, string namelower, string version, bool hasExtension, string watchScript)
    {
        var appPlugins = $"Umbraco/{version}/wwwroot/App_Plugins/{namelower}.frontend";
        yield return $"1. Umbraco — in Umbraco/{version}/:";
        if (hasExtension)
        {
            yield return "     PowerShell: $env:BELLABOOT_DEV='true'; dotnet run";
            yield return "     bash:       BELLABOOT_DEV=true dotnet run";
            yield return "   BELLABOOT_DEV skips the backend's `npm run build` hook, since the watcher below builds the extension.";
        }
        else
        {
            yield return "     dotnet run";
        }
        yield return "   The URL is in Properties/launchSettings.json. Restart it after C# changes.";
        if (!hasExtension) yield break;

        yield return $"2. Extension — in {name}.Extension/ (npm install once), with OUT_DIR pointing at the instance:";
        yield return $"     PowerShell: $env:OUT_DIR=\"$PWD/../{appPlugins}\"; npm run {watchScript}";
        yield return $"     bash:       OUT_DIR=\"$PWD/../{appPlugins}\" npm run {watchScript}";
        yield return "   Output lands in the running site — reload the backoffice, no restart needed.";
        yield return "3. After changing an API controller's contract, with Umbraco running: bellaboot generate";
    }
}
