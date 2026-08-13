using System.CommandLine;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Spectre.Console;

namespace Umbraco.Community.BellaBoot.Commands;

public static class NuGetCommand
{
    public static Command Build()
    {
        var versionArg = new Argument<string?>("version")
        {
            Description = "Umbraco version to target: Latest, LTS, or a semver string (e.g. 17.3.4)",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var outputOpt = new Option<string?>("--output", "-o")
        {
            Description = "Package root directory (defaults to current directory)",
        };
        var modelsModeOpt = new Option<string>("--models-mode", "-mm")
        {
            Description = "Umbraco models generation mode",
            DefaultValueFactory = _ => "SourceCodeAuto",
        };
        var emailOpt = new Option<string>("--email")
        {
            Description = "Default admin email",
            DefaultValueFactory = _ => "admin@example.com",
        };
        var passwordOpt = new Option<string>("--password")
        {
            Description = "Default admin password",
            DefaultValueFactory = _ => "1234567890",
        };
        var friendlyNameOpt = new Option<string>("--friendly-name")
        {
            Description = "Default admin display name",
            DefaultValueFactory = _ => "Administrator",
        };

        var command = new Command("nuget", "Pack the backend as a local NuGet and spin up (or update) an Umbraco test instance that installs it");
        command.Arguments.Add(versionArg);
        command.Options.Add(outputOpt);
        command.Options.Add(modelsModeOpt);
        command.Options.Add(emailOpt);
        command.Options.Add(passwordOpt);
        command.Options.Add(friendlyNameOpt);

        command.SetAction(async (parseResult, ct) =>
        {
            var versionInput = parseResult.GetValue(versionArg);
            var outputPath = parseResult.GetValue(outputOpt);
            var modelsMode = parseResult.GetValue(modelsModeOpt)!;
            var email = parseResult.GetValue(emailOpt)!;
            var password = parseResult.GetValue(passwordOpt)!;
            var friendlyName = parseResult.GetValue(friendlyNameOpt)!;

            AnsiConsole.Write(new FigletText("BellaBoot").Color(Color.HotPink));

            var targetDir = Workspace.ResolveTargetDir(outputPath);

            var backendCsproj = Workspace.FindBackendCsproj(targetDir);
            if (backendCsproj is null)
            {
                AnsiConsole.MarkupLine("[red]Error:[/] No [grey]*.Backend/*.csproj[/] found. Run from your package root after scaffolding.");
                return 1;
            }

            // Resolve Umbraco version
            string versionSelection;
            if (!string.IsNullOrEmpty(versionInput))
            {
                versionSelection = versionInput;
            }
            else
            {
                var choice = AnsiConsole.Prompt(
                    new SelectionPrompt<string>()
                        .Title("Which [bold]Umbraco version[/] do you want to target?")
                        .AddChoices("Latest", "LTS", "Enter a version number"));

                versionSelection = choice == "Enter a version number"
                    ? AnsiConsole.Ask<string>("Version number [grey](e.g. 17.3.4)[/]:")
                    : choice;
            }

            bool isExplicitVersion = versionSelection is not ("Latest" or "LTS");

            string? knownVersion = isExplicitVersion ? versionSelection : null;
            if (versionSelection == "Latest")
            {
                var fetched = await AnsiConsole.Status()
                    .StartAsync("Checking latest release...", async ctx =>
                    {
                        ctx.Spinner(Spinner.Known.Dots);
                        return await TargetCommand.FetchLatestVersionAsync(ct);
                    });
                if (fetched is not null)
                    knownVersion = fetched;
            }

            // A prerelease Umbraco may need a newer framework in the package before packing
            if (knownVersion is not null)
                await Workspace.EnsureBackendFrameworkAsync(backendCsproj, knownVersion, ct);

            // Bump patch version and pack to /nuget
            var (packageId, currentVersion) = ReadPackageInfo(backendCsproj);
            var newVersion = BumpPatch(currentVersion);
            if (newVersion is null)
            {
                AnsiConsole.MarkupLine($"[yellow]Warning:[/] Could not bump version [grey]{currentVersion}[/] — packing as-is.");
                newVersion = currentVersion;
            }
            else
            {
                WriteVersion(backendCsproj, newVersion);
            }

            AnsiConsole.MarkupLine($"  Package     : [cyan]{packageId}[/] [grey]{newVersion}[/]");
            AnsiConsole.MarkupLine($"  Version     : [cyan]{knownVersion ?? versionSelection}[/]");
            AnsiConsole.MarkupLine($"  Models mode : [cyan]{modelsMode}[/]");
            AnsiConsole.WriteLine();

            var nugetDir = Path.Combine(targetDir, "nuget");
            Directory.CreateDirectory(nugetDir);

            var (packCode, packOutput) = await AnsiConsole.Status()
                .StartAsync($"Packing {packageId} {newVersion}...", async ctx =>
                {
                    ctx.Spinner(Spinner.Known.Dots);
                    return await Workspace.RunAsync(
                        "dotnet", ["pack", backendCsproj, "-o", nugetDir, "-c", "Release"], targetDir, ct);
                });

            if (packCode != 0)
            {
                if (newVersion != currentVersion)
                    WriteVersion(backendCsproj, currentVersion);
                AnsiConsole.MarkupLine("[red]dotnet pack failed[/] — version bump reverted.");
                AnsiConsole.MarkupLine($"[grey]{packOutput}[/]");
                return 1;
            }

            AnsiConsole.MarkupLine($"[green]Packed[/] → [grey]nuget/{packageId}.{newVersion}.nupkg[/]");
            AnsiConsole.WriteLine();

            // Reuse an existing instance when we already have one for this version
            if (knownVersion is not null)
            {
                var existingDir = Path.Combine(targetDir, "Umbraco", $"{knownVersion}-nuget");
                if (Directory.Exists(existingDir))
                {
                    AnsiConsole.MarkupLine($"[grey]Umbraco/{knownVersion}-nuget/ already exists[/] — updating package.");
                    return await InstallPackageAsync(existingDir, packageId, newVersion, nugetDir, knownVersion, ct);
                }
            }

            if (!await TargetCommand.EnsureTemplatesAsync(knownVersion, targetDir, ct))
                return 1;

            Directory.CreateDirectory(Path.Combine(targetDir, "Umbraco"));

            var folderName = knownVersion is not null ? $"{knownVersion}-nuget" : "_installing";
            var umbracoProjectDir = Path.Combine(targetDir, "Umbraco", folderName);

            var newArgs = new List<string>
            {
                "new", "umbraco",
                "-n", knownVersion is not null ? $"Umbraco-{knownVersion}-nuget" : "Umbraco",
                "-o", umbracoProjectDir,
                "--models-mode", modelsMode,
                "--email", email,
                "--password", password,
                "--friendly-name", friendlyName,
            };

            if (knownVersion is null && versionSelection is "Latest" or "LTS")
                newArgs.AddRange(["-r", versionSelection]);

            var (newCode, newOutput) = await AnsiConsole.Status()
                .StartAsync($"Installing Umbraco {knownVersion ?? versionSelection}...", async ctx =>
                {
                    ctx.Spinner(Spinner.Known.Dots);
                    return await Workspace.RunAsync("dotnet", [.. newArgs], targetDir, ct);
                });

            if (newCode != 0)
            {
                AnsiConsole.MarkupLine("[red]dotnet new umbraco failed[/]");
                AnsiConsole.MarkupLine($"[grey]{newOutput}[/]");
                return 1;
            }

            // Rename _installing to <version>-nuget when the version had to be detected afterwards
            string resolvedVersion = knownVersion ?? versionSelection;
            var finalProjectDir = umbracoProjectDir;
            if (knownVersion is null)
            {
                var tempCsproj = Directory.GetFiles(umbracoProjectDir, "*.csproj").FirstOrDefault();
                var detected = tempCsproj is not null ? TargetCommand.ExtractUmbracoVersion(tempCsproj) : null;
                if (detected is not null)
                {
                    resolvedVersion = detected;
                    finalProjectDir = Path.Combine(targetDir, "Umbraco", $"{resolvedVersion}-nuget");
                    Directory.Move(umbracoProjectDir, finalProjectDir);
                    var movedCsproj = Path.Combine(finalProjectDir, Path.GetFileName(tempCsproj!));
                    File.Move(movedCsproj, Path.Combine(finalProjectDir, $"Umbraco-{resolvedVersion}-nuget.csproj"));
                }
            }

            // Write nuget.config so the project can restore from the local feed
            WriteNugetConfig(finalProjectDir, nugetDir);

            var (usyncCode, _) = await AnsiConsole.Status()
                .StartAsync("Installing uSync...", async ctx =>
                {
                    ctx.Spinner(Spinner.Known.Dots);
                    return await Workspace.RunAsync(
                        "dotnet", ["add", "package", "uSync"], finalProjectDir, ct);
                });

            if (usyncCode != 0)
                AnsiConsole.MarkupLine("[yellow]Warning:[/] uSync install failed — add manually with [grey]dotnet add package uSync[/]");

            var slnxPath = Directory.GetFiles(targetDir, "*.slnx").FirstOrDefault();
            if (slnxPath is not null)
                TargetCommand.AddProjectToSolution(slnxPath, finalProjectDir, targetDir);

            return await InstallPackageAsync(finalProjectDir, packageId, newVersion, nugetDir, resolvedVersion, ct);
        });

        return command;
    }

    private static async Task<int> InstallPackageAsync(
        string projectDir, string packageId, string packageVersion, string nugetDir,
        string umbracoVersion, CancellationToken ct)
    {
        var (pkgCode, pkgOutput) = await AnsiConsole.Status()
            .StartAsync($"Installing {packageId} {packageVersion} from local feed...", async ctx =>
            {
                ctx.Spinner(Spinner.Known.Dots);
                return await Workspace.RunAsync(
                    "dotnet", ["add", "package", packageId, "--source", nugetDir, "--version", packageVersion],
                    projectDir, ct);
            });

        if (pkgCode != 0)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] Could not install [cyan]{packageId}[/] — add manually.");
            AnsiConsole.MarkupLine($"[grey]{pkgOutput}[/]");
            return 1;
        }

        var displayVersion = $"{umbracoVersion}-nuget";
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"[bold green]Done![/] Umbraco [cyan]{displayVersion}[/] with [cyan]{packageId} {packageVersion}[/] at [grey]Umbraco/{displayVersion}/[/]");
        AnsiConsole.MarkupLine($"[grey]cd Umbraco/{displayVersion} && dotnet run[/]");
        return 0;
    }

    internal static (string packageId, string currentVersion) ReadPackageInfo(string csprojPath)
    {
        var doc = XDocument.Load(csprojPath);
        return (
            doc.Descendants("PackageId").FirstOrDefault()?.Value ?? Path.GetFileNameWithoutExtension(csprojPath),
            doc.Descendants("Version").FirstOrDefault()?.Value ?? "0.0.0");
    }

    internal static string? Bump(string version, string part = "patch")
    {
        var match = Regex.Match(version, @"^(\d+)\.(\d+)\.(\d+)(.*)$");
        if (!match.Success)
            return null;

        var major = int.Parse(match.Groups[1].Value);
        var minor = int.Parse(match.Groups[2].Value);
        var patch = int.Parse(match.Groups[3].Value);

        return part switch
        {
            "major" => $"{major + 1}.0.0{match.Groups[4].Value}",
            "minor" => $"{major}.{minor + 1}.0{match.Groups[4].Value}",
            _ => $"{major}.{minor}.{patch + 1}{match.Groups[4].Value}",
        };
    }

    private static string? BumpPatch(string version) => Bump(version);

    internal static void WriteVersion(string csprojPath, string version)
    {
        var doc = XDocument.Load(csprojPath);
        var versionEl = doc.Descendants("Version").FirstOrDefault();
        if (versionEl is null)
            return;

        versionEl.Value = version;

        var xmlSettings = new XmlWriterSettings { OmitXmlDeclaration = true, Indent = true };
        using var writer = XmlWriter.Create(csprojPath, xmlSettings);
        doc.Save(writer);
    }

    private static void WriteNugetConfig(string projectDir, string nugetDir)
    {
        var relativePath = Path.GetRelativePath(projectDir, nugetDir).Replace('\\', '/');
        var content = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <add key="local" value="{relativePath}" />
              </packageSources>
            </configuration>
            """;
        File.WriteAllText(Path.Combine(projectDir, "nuget.config"), content, System.Text.Encoding.UTF8);
    }
}
