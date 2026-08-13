using System.CommandLine;
using Spectre.Console;

namespace Umbraco.Community.BellaBoot.Commands;

public static class PublishCommand
{
    public static Command Build()
    {
        var outputOpt = new Option<string?>("--output", "-o")
        {
            Description = "Package root directory (defaults to current directory)",
        };
        var minorOpt = new Option<bool>("--minor")
        {
            Description = "Bump the minor version instead of the patch version",
        };
        var majorOpt = new Option<bool>("--major")
        {
            Description = "Bump the major version instead of the patch version",
        };
        var noBumpOpt = new Option<bool>("--no-bump")
        {
            Description = "Publish the current version without bumping",
        };
        var apiKeyOpt = new Option<string?>("--api-key")
        {
            Description = "NuGet API key (defaults to the NUGET_API_KEY environment variable)",
        };
        var sourceOpt = new Option<string>("--source")
        {
            Description = "NuGet source to push to",
            DefaultValueFactory = _ => "https://api.nuget.org/v3/index.json",
        };
        var yesOpt = new Option<bool>("--yes", "-y")
        {
            Description = "Skip the confirmation prompt",
        };

        var command = new Command("publish", "Bump the backend version, pack a Release build, and push it to NuGet");
        command.Options.Add(outputOpt);
        command.Options.Add(minorOpt);
        command.Options.Add(majorOpt);
        command.Options.Add(noBumpOpt);
        command.Options.Add(apiKeyOpt);
        command.Options.Add(sourceOpt);
        command.Options.Add(yesOpt);

        command.SetAction(async (parseResult, ct) =>
        {
            var outputPath = parseResult.GetValue(outputOpt);
            var minor = parseResult.GetValue(minorOpt);
            var major = parseResult.GetValue(majorOpt);
            var noBump = parseResult.GetValue(noBumpOpt);
            var apiKey = parseResult.GetValue(apiKeyOpt) ?? Environment.GetEnvironmentVariable("NUGET_API_KEY");
            var source = parseResult.GetValue(sourceOpt)!;
            var yes = parseResult.GetValue(yesOpt);

            AnsiConsole.Write(new FigletText("BellaBoot").Color(Color.HotPink));

            var targetDir = Workspace.ResolveTargetDir(outputPath);

            var backendCsproj = Workspace.FindBackendCsproj(targetDir);
            if (backendCsproj is null)
            {
                AnsiConsole.MarkupLine("[red]Error:[/] No [grey]*.Backend/*.csproj[/] found. Run from your package root.");
                return 1;
            }

            if (string.IsNullOrEmpty(apiKey))
            {
                AnsiConsole.MarkupLine("[red]Error:[/] No API key. Pass [grey]--api-key[/] or set the [grey]NUGET_API_KEY[/] environment variable.");
                return 1;
            }

            var (packageId, currentVersion) = NuGetCommand.ReadPackageInfo(backendCsproj);

            var publishVersion = currentVersion;
            if (!noBump)
            {
                var part = major ? "major" : minor ? "minor" : "patch";
                var bumped = NuGetCommand.Bump(currentVersion, part);
                if (bumped is null)
                {
                    AnsiConsole.MarkupLine($"[red]Error:[/] Could not bump version [grey]{currentVersion}[/] — use [grey]--no-bump[/] to publish as-is.");
                    return 1;
                }
                publishVersion = bumped;
            }

            AnsiConsole.MarkupLine($"  Package : [cyan]{packageId}[/]");
            AnsiConsole.MarkupLine($"  Version : [cyan]{currentVersion}[/] → [cyan]{publishVersion}[/]");
            AnsiConsole.MarkupLine($"  Source  : [grey]{source}[/]");
            AnsiConsole.WriteLine();

            if (!yes && !AnsiConsole.Confirm($"Publish [cyan]{packageId} {publishVersion}[/] to [grey]{source}[/]?", defaultValue: false))
            {
                AnsiConsole.MarkupLine("[grey]Aborted.[/]");
                return 0;
            }

            if (publishVersion != currentVersion)
                NuGetCommand.WriteVersion(backendCsproj, publishVersion);

            var nugetDir = Path.Combine(targetDir, "nuget");
            Directory.CreateDirectory(nugetDir);

            var (packCode, packOutput) = await AnsiConsole.Status()
                .StartAsync($"Packing {packageId} {publishVersion}...", async ctx =>
                {
                    ctx.Spinner(Spinner.Known.Dots);
                    return await Workspace.RunAsync(
                        "dotnet", ["pack", backendCsproj, "-o", nugetDir, "-c", "Release"], targetDir, ct);
                });

            if (packCode != 0)
            {
                if (publishVersion != currentVersion)
                    NuGetCommand.WriteVersion(backendCsproj, currentVersion);
                AnsiConsole.MarkupLine("[red]dotnet pack failed[/] — version bump reverted.");
                AnsiConsole.MarkupLine($"[grey]{packOutput}[/]");
                return 1;
            }

            var nupkg = Path.Combine(nugetDir, $"{packageId}.{publishVersion}.nupkg");

            var (pushCode, pushOutput) = await AnsiConsole.Status()
                .StartAsync($"Pushing {packageId} {publishVersion}...", async ctx =>
                {
                    ctx.Spinner(Spinner.Known.Dots);
                    return await Workspace.RunAsync(
                        "dotnet", ["nuget", "push", nupkg, "--api-key", apiKey, "--source", source, "--skip-duplicate"],
                        targetDir, ct);
                });

            if (pushCode != 0)
            {
                AnsiConsole.MarkupLine("[red]dotnet nuget push failed[/] — the version bump was kept (the .nupkg is in nuget/).");
                AnsiConsole.MarkupLine($"[grey]{pushOutput}[/]");
                return 1;
            }

            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine($"[bold green]Published![/] [cyan]{packageId} {publishVersion}[/] → [grey]{source}[/]");
            return 0;
        });

        return command;
    }
}
