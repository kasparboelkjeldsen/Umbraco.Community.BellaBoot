using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Spectre.Console;

namespace Umbraco.Community.BellaBoot.Commands;

// Turns a cloned Umbraco Cloud repository (the stock Cloud template: .umbraco → src/UmbracoProject)
// into a BellaBoot project: renamed site project, IDEDevelopment, commandments + deterministic keys,
// Vue frontend + backoffice extensions under src/, Umbraco Deploy instead of uSync.
public static class AdaptCommand
{
    public static Command Build()
    {
        var pathArg = new Argument<string?>("path")
        {
            Description = "Root of the cloned Umbraco Cloud repository (the folder with the .umbraco file; defaults to current directory)",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var nameOpt = new Option<string?>("--name", "-n")
        {
            Description = "Project name — normalized to a namespace (hvadskalvi becomes Hvadskalvi); prompted when omitted",
        };
        var assetsOpt = new Option<string?>("--assets")
        {
            HelpName = "commit|ci",
            Description = "How built frontend assets reach Cloud: commit (git push deploys everything) or ci (gitignored, CI builds and deploys via the Cloud API)",
        };
        var liveUrlOpt = new Option<string?>("--live-url")
        {
            Description = "Live environment URL → UmbracoApplicationUrl in appsettings.Production.json (required by production runtime mode)",
        };
        var stagingUrlOpt = new Option<string?>("--staging-url")
        {
            Description = "Staging environment URL → UmbracoApplicationUrl in appsettings.Staging.json",
        };
        var agentToolsOpt = AgentTools.Option();
        var yesOpt = new Option<bool>("--yes", "-y")
        {
            Description = "Don't ask for confirmation (prompts for missing values still appear)",
        };

        var command = new Command("adapt", "Adapt a cloned Umbraco Cloud project into a BellaBoot project (instead of new project)");
        command.Arguments.Add(pathArg);
        command.Options.Add(nameOpt);
        command.Options.Add(assetsOpt);
        command.Options.Add(liveUrlOpt);
        command.Options.Add(stagingUrlOpt);
        command.Options.Add(agentToolsOpt);
        command.Options.Add(yesOpt);

        command.SetAction(async (parseResult, ct) =>
        {
            var root = Workspace.ResolveTargetDir(parseResult.GetValue(pathArg));
            var nameInput = parseResult.GetValue(nameOpt);
            var assetsInput = parseResult.GetValue(assetsOpt);
            var liveUrl = parseResult.GetValue(liveUrlOpt);
            var stagingUrl = parseResult.GetValue(stagingUrlOpt);
            var yes = parseResult.GetValue(yesOpt);

            AnsiConsole.Write(new FigletText("BellaBoot").Color(Color.HotPink));

            var markerPath = Path.Combine(root, ".umbraco");
            if (!File.Exists(markerPath))
            {
                AnsiConsole.MarkupLine($"[red]Error:[/] No [grey].umbraco[/] file in [grey]{Markup.Escape(root)}[/] — this doesn't look like an Umbraco Cloud repository.");
                AnsiConsole.MarkupLine("Clone the Cloud project's git repository and run this from its root.");
                return 1;
            }

            if (ReadCloudMarker(markerPath) is not { } cloudProject)
            {
                AnsiConsole.MarkupLine("[red]Error:[/] Could not read [grey]base[/]/[grey]csproj[/] from [grey].umbraco[/].");
                return 1;
            }
            var (baseRel, csprojName) = cloudProject;

            var projectDir = Path.GetFullPath(Path.Combine(root, baseRel));
            var csprojPath = Path.Combine(projectDir, csprojName);
            if (!File.Exists(csprojPath))
            {
                AnsiConsole.MarkupLine($"[red]Error:[/] [grey].umbraco[/] points at [grey]{Markup.Escape(baseRel)}/{Markup.Escape(csprojName)}[/], which does not exist.");
                return 1;
            }

            if (File.Exists(Path.Combine(projectDir, "Composers", "ProjectComposer.cs")))
            {
                AnsiConsole.MarkupLine($"[yellow]{Markup.Escape(baseRel)} is already adapted[/] (Composers/ProjectComposer.cs exists). Nothing to do.");
                return 0;
            }

            var propsPath = FindPackagesProps(projectDir, root);
            var umbracoVersion = ReadPackageVersion(propsPath, "Umbraco.Cms") ?? TargetCommand.ExtractUmbracoVersion(csprojPath);
            var umbMajor = NewProjectCommand.ExtractMajor(umbracoVersion);
            if (umbMajor is null)
            {
                AnsiConsole.MarkupLine("[red]Error:[/] Could not find the Umbraco.Cms version in Directory.Packages.props or the csproj.");
                return 1;
            }

            var name = ResolveName(nameInput, root);
            if (name is null)
                return 1;

            var commitAssets = ResolveAssetsMode(assetsInput);
            if (commitAssets is null)
                return 1;

            if (!yes && AnsiConsole.Profile.Capabilities.Interactive)
            {
                liveUrl ??= AskOptionalUrl("Live environment URL [grey](UmbracoApplicationUrl for Production — Enter to skip)[/]:");
                stagingUrl ??= AskOptionalUrl("Staging environment URL [grey](Enter to skip / no staging)[/]:");
            }

            var oldProjectName = Path.GetFileNameWithoutExtension(csprojName);
            var newProjectDir = Path.Combine(Path.GetDirectoryName(projectDir)!, $"{name}.Umbraco");
            var srcDir = Path.GetDirectoryName(newProjectDir)!;
            var srcRel = Path.GetRelativePath(root, srcDir).Replace('\\', '/');
            if (srcRel != "src")
            {
                AnsiConsole.MarkupLine($"[red]Error:[/] Expected the Cloud project under [grey]src/[/], found [grey]{Markup.Escape(baseRel)}[/].");
                return 1;
            }

            var flavor = ProjectFlavor.Cloud(commitAssets.Value, parseResult.GetValue(agentToolsOpt)!);

            var summary = new Table().Border(TableBorder.Rounded).BorderColor(Color.HotPink)
                .AddColumn("[bold]Adapting[/]").AddColumn("");
            summary.AddRow("Repository", Markup.Escape(root));
            summary.AddRow("Umbraco", $"{umbracoVersion}{(UmbracoReleases.IsSupported(umbracoVersion!) ? "" : $" [yellow](below {UmbracoReleases.Minimum} — upgrade when Cloud offers it)[/]")}");
            summary.AddRow("Rename", projectDir == newProjectDir ? "[grey]already named[/]" : $"{Markup.Escape(baseRel)} → src/{name}.Umbraco");
            summary.AddRow("Dev mode", "IDEDevelopment: SourceCodeAuto models locally, Production runtime mode on Cloud");
            summary.AddRow("Add", $"commandments migration plan (fixed keys), src/{name}.Frontend, src/{name}.BackofficeExtensions, AGENTS.md");
            summary.AddRow("Agent tools", string.Join(" + ", new[] { flavor.UsesMcp ? "Umbraco MCP server (.mcp.json)" : null, flavor.UsesCli ? "bellaboot drive (agent skill)" : null }.OfType<string>()));
            summary.AddRow("Assets", commitAssets.Value ? "committed — git push to Cloud deploys everything" : "gitignored — CI builds them and deploys via the Cloud API (cloud.zipignore)");
            summary.AddRow("Live URL", string.IsNullOrWhiteSpace(liveUrl) ? "[yellow]not set[/]" : Markup.Escape(liveUrl));
            summary.AddRow("Staging URL", string.IsNullOrWhiteSpace(stagingUrl) ? "[grey]not set[/]" : Markup.Escape(stagingUrl));
            AnsiConsole.Write(summary);

            var dirty = await GitStatusAsync(root, ct);
            if (dirty is { Length: > 0 })
                AnsiConsole.MarkupLine("[yellow]Warning:[/] the working tree has uncommitted changes — adapt touches many files, so commit or stash first if you want a clean diff.");

            if (!yes && !AnsiConsole.Confirm("Adapt this repository?"))
                return 1;

            if (projectDir != newProjectDir)
            {
                if (Directory.Exists(newProjectDir))
                {
                    AnsiConsole.MarkupLine($"[red]Error:[/] [grey]src/{name}.Umbraco[/] already exists.");
                    return 1;
                }
                RenameProject(root, markerPath, projectDir, newProjectDir, oldProjectName, name);
                AnsiConsole.MarkupLine($"[green]Renamed[/] {Markup.Escape(baseRel)} → src/{name}.Umbraco");
            }

            var newCsproj = Path.Combine(newProjectDir, $"{name}.Umbraco.csproj");
            ConvertToIdeDevelopment(newCsproj, propsPath, newProjectDir, name, liveUrl, stagingUrl);
            AnsiConsole.MarkupLine("[green]Converted[/] to IDEDevelopment");

            NewProjectCommand.WriteCommandmentsCode(name, newProjectDir);
            AnsiConsole.MarkupLine("[green]Added[/] commandments migration plan + notification handlers");

            if (Directory.Exists(Path.Combine(srcDir, $"{name}.Frontend")))
                AnsiConsole.MarkupLine($"[yellow]src/{name}.Frontend already exists[/] — skipped.");
            else
                NewProjectCommand.WriteFrontend(name, srcDir);

            if (Directory.Exists(Path.Combine(srcDir, $"{name}.BackofficeExtensions")))
                AnsiConsole.MarkupLine($"[yellow]src/{name}.BackofficeExtensions already exists[/] — skipped.");
            else
                NewProjectCommand.WriteBackoffice(name, umbMajor, srcDir);

            NewProjectCommand.WriteAgentToolsAndRules(name, umbMajor, root, newProjectDir, flavor);
            NewProjectCommand.WriteAgentDocs(name, root, flavor);
            WriteSolution(root, name, flavor, oldProjectName);

            if (!commitAssets.Value)
                ConfigureCiAssets(root, name);

            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine("[bold green]Done![/]");
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine("[bold]Next steps[/]");
            AnsiConsole.MarkupLine($"  [grey]cd src/{name}.Frontend && npm install && npm run build[/]");
            AnsiConsole.MarkupLine($"  [grey]cd src/{name}.BackofficeExtensions && npm install && npm run build[/]");
            AnsiConsole.MarkupLine($"  [grey]cd src/{name}.Umbraco && dotnet run[/]   first local run: installer or restore from Cloud; then the migration plan runs");
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine("[bold]Before you push to Umbraco Cloud[/]");
            if (string.IsNullOrWhiteSpace(liveUrl) || string.IsNullOrWhiteSpace(stagingUrl))
            {
                AnsiConsole.MarkupLine("  [yellow]•[/] Production runtime mode refuses to boot without a fixed application URL. Set it per environment —");
                AnsiConsole.MarkupLine("    [grey]Umbraco:CMS:WebRouting:UmbracoApplicationUrl[/] in appsettings.Production.json / appsettings.Staging.json,");
                AnsiConsole.MarkupLine("    or [grey]Umbraco__CMS__WebRouting__UmbracoApplicationUrl[/] in the Cloud portal — for every non-Development environment.");
            }
            AnsiConsole.MarkupLine(commitAssets.Value
                ? "  [yellow]•[/] Build both npm projects and commit their output — Cloud only builds the .NET project."
                : "  [yellow]•[/] Built assets are gitignored: deploy through your CI pipeline (npm build → zip with cloud.zipignore → Cloud deployment API), not a direct git push.");
            AnsiConsole.MarkupLine("  [yellow]•[/] Schema travels with Umbraco Deploy: commit [grey]umbraco/Deploy/Revision/*.uda[/] alongside the code that needs it.");
            AnsiConsole.MarkupLine("  [yellow]•[/] Review the diff — the rename touches .umbraco, the csproj and launchSettings.json.");

            return 0;
        });

        return command;
    }

    private static (string baseRel, string csproj)? ReadCloudMarker(string markerPath)
    {
        var text = File.ReadAllText(markerPath);
        var baseMatch = Regex.Match(text, @"(?m)^\s*base\s*=\s*""([^""]+)""");
        var csprojMatch = Regex.Match(text, @"(?m)^\s*csproj\s*=\s*""([^""]+)""");
        return baseMatch.Success && csprojMatch.Success
            ? (baseMatch.Groups[1].Value, csprojMatch.Groups[1].Value)
            : null;
    }

    private static string? ResolveName(string? nameInput, string root)
    {
        var raw = nameInput;
        if (string.IsNullOrWhiteSpace(raw))
        {
            var suggestion = NewProjectCommand.NormalizeName(Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar))) ?? "My.Project";
            raw = AnsiConsole.Prompt(new TextPrompt<string>("Project name [grey](namespace, e.g. Acme.Web)[/]:").DefaultValue(suggestion));
        }

        var name = NewProjectCommand.NormalizeName(raw);
        if (name is null)
            AnsiConsole.MarkupLine($"[red]Error:[/] [grey]{Markup.Escape(raw)}[/] cannot be normalized to a valid namespace (segments must not start with a digit).");
        else if (name != raw)
            AnsiConsole.MarkupLine($"Project name: [cyan]{name}[/] [grey](from {Markup.Escape(raw)})[/]");
        return name;
    }

    private static bool? ResolveAssetsMode(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            const string commit = "Commit built assets — a plain git push to Cloud deploys everything";
            const string ci = "CI builds assets — gitignored; a pipeline builds and deploys via the Cloud API";
            return AnsiConsole.Prompt(new SelectionPrompt<string>()
                .Title("How should the built [bold]frontend assets[/] reach Umbraco Cloud?")
                .AddChoices(commit, ci)) == commit;
        }

        return input.ToLowerInvariant() switch
        {
            "commit" => true,
            "ci" => false,
            _ => Invalid(),
        };

        static bool? Invalid()
        {
            AnsiConsole.MarkupLine("[red]Error:[/] --assets must be [grey]commit[/] or [grey]ci[/].");
            return null;
        }
    }

    private static string? AskOptionalUrl(string prompt)
    {
        var value = AnsiConsole.Prompt(new TextPrompt<string>(prompt).AllowEmpty()).Trim();
        return value.Length == 0 ? null : value;
    }

    private static async Task<string?> GitStatusAsync(string root, CancellationToken ct)
    {
        try
        {
            var (code, output) = await Workspace.RunAsync("git", ["status", "--porcelain"], root, ct);
            return code == 0 ? output.Trim() : null;
        }
        catch
        {
            return null;
        }
    }

    // CPM: Directory.Packages.props sits at the repository root in the Cloud template
    private static string? FindPackagesProps(string projectDir, string root)
    {
        for (var dir = projectDir; dir is not null; dir = Path.GetDirectoryName(dir))
        {
            var candidate = Path.Combine(dir, "Directory.Packages.props");
            if (File.Exists(candidate))
                return candidate;
            if (string.Equals(Path.GetFullPath(dir).TrimEnd('\\', '/'), root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                break;
        }
        return null;
    }

    private static string? ReadPackageVersion(string? propsPath, string packageId)
    {
        if (propsPath is null)
            return null;
        return XDocument.Load(propsPath).Descendants("PackageVersion")
            .FirstOrDefault(e => string.Equals(e.Attribute("Include")?.Value, packageId, StringComparison.OrdinalIgnoreCase))
            ?.Attribute("Version")?.Value;
    }

    private static void RenameProject(string root, string markerPath, string projectDir, string newProjectDir, string oldName, string name)
    {
        // Build output carries the old assembly name; let the next build regenerate it
        foreach (var generated in new[] { "bin", "obj" })
        {
            var dir = Path.Combine(projectDir, generated);
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }

        Directory.Move(projectDir, newProjectDir);
        File.Move(Path.Combine(newProjectDir, $"{oldName}.csproj"), Path.Combine(newProjectDir, $"{name}.Umbraco.csproj"));

        var marker = File.ReadAllText(markerPath);
        marker = Regex.Replace(marker, @"(?m)^(\s*base\s*=\s*"")[^""]+("")", $"${{1}}src/{name}.Umbraco$2");
        marker = Regex.Replace(marker, @"(?m)^(\s*csproj\s*=\s*"")[^""]+("")", $"${{1}}{name}.Umbraco.csproj$2");
        WriteText(markerPath, marker);

        var launchSettings = Path.Combine(newProjectDir, "Properties", "launchSettings.json");
        if (File.Exists(launchSettings))
            WriteText(launchSettings, File.ReadAllText(launchSettings).Replace($"\"{oldName}\":", $"\"{name}.Umbraco\":"));

        // Namespaces follow the project name (the stock template has none, but a lived-in repo may)
        var excluded = new[] { "bin", "obj", "umbraco", "wwwroot", "node_modules" };
        foreach (var file in Directory.EnumerateFiles(newProjectDir, "*.*", SearchOption.AllDirectories)
                     .Where(f => f.EndsWith(".cs") || f.EndsWith(".cshtml"))
                     .Where(f => !Path.GetRelativePath(newProjectDir, f).Split(Path.DirectorySeparatorChar).Any(excluded.Contains)))
        {
            var text = File.ReadAllText(file);
            var updated = Regex.Replace(text, $@"\b(namespace|using)(\s+){Regex.Escape(oldName)}(?=[.;\s])", $"$1$2{name}.Umbraco");
            if (updated != text)
                WriteText(file, updated);
        }
    }

    private static void ConvertToIdeDevelopment(string csprojPath, string? propsPath, string projectDir, string name, string? liveUrl, string? stagingUrl)
    {
        // The backoffice development-mode package turns on Razor runtime compilation, which
        // production runtime mode refuses — views compile at build time instead
        EditXml(csprojPath, doc =>
        {
            RemoveElements(doc.Descendants("PackageReference")
                .Where(e => e.Attribute("Include")?.Value == "Umbraco.Cms.DevelopmentMode.Backoffice"));
            RemoveElements(doc.Descendants().Where(e => e.Name.LocalName is "RazorCompileOnBuild" or "RazorCompileOnPublish"));
        });

        if (propsPath is not null)
            EditXml(propsPath, doc => RemoveElements(doc.Descendants("PackageVersion")
                .Where(e => e.Attribute("Include")?.Value == "Umbraco.Cms.DevelopmentMode.Backoffice")));

        EditJson(Path.Combine(projectDir, "appsettings.json"), cms =>
        {
            Section(cms, "Runtime")["Mode"] = "Production";
            Section(cms, "ModelsBuilder")["ModelsMode"] = "Nothing";
        });

        EditJson(Path.Combine(projectDir, "appsettings.Development.json"), cms =>
            Section(cms, "Runtime")["Mode"] = "Development");
        NewProjectCommand.ConfigureModelsBuilder(projectDir, name);

        if (!string.IsNullOrWhiteSpace(liveUrl))
            EditJson(Path.Combine(projectDir, "appsettings.Production.json"), cms =>
                Section(cms, "WebRouting")["UmbracoApplicationUrl"] = liveUrl);
        if (!string.IsNullOrWhiteSpace(stagingUrl))
            EditJson(Path.Combine(projectDir, "appsettings.Staging.json"), cms =>
                Section(cms, "WebRouting")["UmbracoApplicationUrl"] = stagingUrl);
    }

    private static void WriteSolution(string root, string name, ProjectFlavor flavor, string oldProjectName)
    {
        var existing = Directory.GetFiles(root, "*.slnx").FirstOrDefault();
        if (existing is null)
        {
            var content = TemplateLoader.Load("Project.Solution.slnx")
                .Replace("{src}", flavor.Src)
                .Replace("{name}", name);
            NewProjectCommand.WriteFile(root, $"{name}.slnx", content);
            return;
        }

        EditXml(existing, doc =>
        {
            var solution = doc.Root!;
            foreach (var project in solution.Descendants("Project"))
            {
                var path = project.Attribute("Path")?.Value.Replace('\\', '/');
                if (path is not null && path.EndsWith($"/{oldProjectName}.csproj", StringComparison.OrdinalIgnoreCase))
                    project.SetAttributeValue("Path", $"src/{name}.Umbraco/{name}.Umbraco.csproj");
            }

            var paths = solution.Descendants("Project")
                .Select(p => p.Attribute("Path")?.Value.Replace('\\', '/'))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var path in new[]
                     {
                         $"src/{name}.Umbraco/{name}.Umbraco.csproj",
                         $"src/{name}.Frontend/{name}.Frontend.esproj",
                         $"src/{name}.BackofficeExtensions/{name}.BackofficeExtensions.esproj",
                     })
            {
                if (!paths.Contains(path))
                    solution.Add(new XElement("Project", new XAttribute("Path", path)));
            }
        });
    }

    private static void ConfigureCiAssets(string root, string name)
    {
        var gitignore = Path.Combine(root, ".gitignore");
        var block = $"""

            # Built by CI before deploying to Umbraco Cloud (bellaboot adapt --assets ci) — never committed
            src/{name}.Umbraco/wwwroot/dist/
            src/{name}.Umbraco/App_Plugins/{name.ToLowerInvariant()}.extensions/

            """;
        var current = File.Exists(gitignore) ? File.ReadAllText(gitignore) : "";
        if (!current.Contains($"src/{name}.Umbraco/wwwroot/dist/"))
            WriteText(gitignore, current.TrimEnd() + Environment.NewLine + block);

        if (!File.Exists(Path.Combine(root, "cloud.zipignore")))
            NewProjectCommand.WriteFile(root, "cloud.zipignore", TemplateLoader.Load("Project.CloudZipIgnore.txt"));
    }

    private static JsonObject Section(JsonObject parent, string name) =>
        parent[name] as JsonObject ?? (JsonObject)(parent[name] = new JsonObject());

    private static void EditJson(string path, Action<JsonObject> editCms)
    {
        var json = File.Exists(path)
            ? JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!.AsObject()
            : new JsonObject { ["$schema"] = "appsettings-schema.json" };
        editCms(Section(Section(json, "Umbraco"), "CMS"));
        WriteText(path, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void EditXml(string path, Action<XDocument> edit)
    {
        var doc = XDocument.Load(path, LoadOptions.PreserveWhitespace);
        edit(doc);

        // Drop property/item groups the edit left with nothing but comments and whitespace
        foreach (var group in doc.Descendants().Where(e => e.Name.LocalName is "PropertyGroup" or "ItemGroup" && !e.Elements().Any()).ToList())
            RemoveElements([group]);

        var settings = new XmlWriterSettings { OmitXmlDeclaration = doc.Declaration is null, Encoding = new System.Text.UTF8Encoding(false) };
        using var writer = XmlWriter.Create(path, settings);
        doc.Save(writer);
    }

    // Removes elements together with their own line's indentation and a directly preceding comment
    private static void RemoveElements(IEnumerable<XElement> elements)
    {
        foreach (var element in elements.ToList())
        {
            if (element.PreviousNode is XText { Value: var ws } && string.IsNullOrWhiteSpace(ws)
                && ws.Contains('\n') && element.PreviousNode.PreviousNode is XComment comment)
            {
                if (comment.PreviousNode is XText commentWs && string.IsNullOrWhiteSpace(commentWs.Value))
                    commentWs.Remove();
                comment.Remove();
            }
            if (element.PreviousNode is XText indent && string.IsNullOrWhiteSpace(indent.Value))
                indent.Remove();
            element.Remove();
        }
    }

    private static void WriteText(string path, string content) =>
        File.WriteAllText(path, content, new System.Text.UTF8Encoding(false));
}
