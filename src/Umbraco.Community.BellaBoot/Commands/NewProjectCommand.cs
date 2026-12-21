using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Spectre.Console;

namespace Umbraco.Community.BellaBoot.Commands;

public static class NewProjectCommand
{
    public static Command Build()
    {
        var nameArg = new Argument<string>("name")
        {
            Description = "Project name — normalized to a valid namespace (my-project becomes My.Project)",
        };
        var versionArg = new Argument<string?>("version")
        {
            Description = "Umbraco version (17.5+): Latest (default), LTS, a major (19), a minor (17.8) or exact (17.8.2)",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var outputOpt = new Option<string?>("--output", "-o")
        {
            Description = "Directory to create the project folder in (defaults to current directory)",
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

        var agentToolsOpt = AgentTools.Option();

        var command = new Command("project", "Scaffold a full Umbraco site project (agency base: site + Vue frontend + backoffice extensions)");
        command.Arguments.Add(nameArg);
        command.Arguments.Add(versionArg);
        command.Options.Add(outputOpt);
        command.Options.Add(emailOpt);
        command.Options.Add(passwordOpt);
        command.Options.Add(friendlyNameOpt);
        command.Options.Add(agentToolsOpt);

        command.SetAction(async (parseResult, ct) =>
        {
            var rawName = parseResult.GetValue(nameArg)!;
            var versionInput = parseResult.GetValue(versionArg);
            var outputPath = parseResult.GetValue(outputOpt);
            var email = parseResult.GetValue(emailOpt)!;
            var password = parseResult.GetValue(passwordOpt)!;
            var friendlyName = parseResult.GetValue(friendlyNameOpt)!;
            var agentTools = parseResult.GetValue(agentToolsOpt)!;

            AnsiConsole.Write(new FigletText("BellaBoot").Color(Color.HotPink));

            var name = NormalizeName(rawName);
            if (name is null)
            {
                AnsiConsole.MarkupLine($"[red]Error:[/] [grey]{rawName}[/] cannot be normalized to a valid namespace (segments must not start with a digit).");
                return 1;
            }

            var targetDir = Workspace.ResolveTargetDir(outputPath);
            var projectRoot = Path.Combine(targetDir, name);
            if (Directory.Exists(projectRoot))
            {
                AnsiConsole.MarkupLine($"[red]Error:[/] [grey]{projectRoot}[/] already exists.");
                return 1;
            }

            AnsiConsole.MarkupLine($"Scaffolding [bold green]{name}[/]{(name == rawName ? "" : $" [grey](from {rawName})[/]")}");
            AnsiConsole.WriteLine();

            // Resolve the Umbraco version so templates, uSync and the backoffice npm package can pin to it
            var choice = await UmbracoReleases.ChooseAsync(versionInput ?? "Latest", ct);
            if (choice is null)
                return 1;

            var versionSelection = choice.Selection;
            var knownVersion = choice.Version;

            AnsiConsole.MarkupLine($"  Version : [cyan]{knownVersion ?? versionSelection}[/]");
            AnsiConsole.WriteLine();

            Directory.CreateDirectory(targetDir);
            if (!await TargetCommand.EnsureTemplatesAsync(knownVersion, targetDir, ct))
                return 1;

            Directory.CreateDirectory(projectRoot);
            var umbracoDir = Path.Combine(projectRoot, $"{name}.Umbraco");

            var newArgs = new List<string>
            {
                "new", "umbraco",
                "-n", $"{name}.Umbraco",
                "-o", umbracoDir,
                "-dm", "IDEDevelopment",
                "-mm", "SourceCodeAuto",
                "--development-database-type", "SQLite",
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
                    return await Workspace.RunAsync("dotnet", [.. newArgs], projectRoot, ct);
                });

            if (newCode != 0)
            {
                AnsiConsole.MarkupLine("[red]dotnet new umbraco failed[/]");
                AnsiConsole.MarkupLine($"[grey]{newOutput}[/]");
                return 1;
            }

            var resolvedVersion = knownVersion ?? Workspace.DetectRestoredUmbracoVersion(umbracoDir);
            if (resolvedVersion is null && FindUmbracoCsproj(umbracoDir) is { } csproj)
                resolvedVersion = TargetCommand.ExtractUmbracoVersion(csproj);
            var umbMajor = ExtractMajor(resolvedVersion);
            if (umbMajor is null)
            {
                umbMajor = "17";
                AnsiConsole.MarkupLine("[yellow]Warning:[/] Could not detect the Umbraco major — [grey]@umbraco-cms/backoffice[/] pinned to ^17.0.0; adjust if needed.");
            }

            ConfigureModelsBuilder(umbracoDir, name);

            await Workspace.InstallUsyncAsync(umbracoDir, resolvedVersion ?? versionSelection, ct);

            var flavor = ProjectFlavor.Local(agentTools);
            WriteCommandmentsCode(name, umbracoDir);
            WriteFrontend(name, projectRoot);
            WriteBackoffice(name, umbMajor, projectRoot);
            WriteAgentToolsAndRules(name, umbMajor, projectRoot, umbracoDir, flavor);

            WriteFile(projectRoot, $"{name}.slnx", T("Solution.slnx", flavor).Tok(name, flavor));
            WriteAgentDocs(name, projectRoot, flavor);

            var table = new Table()
                .Border(TableBorder.Rounded)
                .BorderColor(Color.HotPink)
                .AddColumn("[bold]Created[/]")
                .AddColumn("[bold]Notes[/]");
            table.AddRow($"[green]{name}.slnx[/]", "Solution file");
            table.AddRow($"[green]{name}.Umbraco/[/]", $"Umbraco {resolvedVersion ?? versionSelection} + uSync, commandments migration plan,\nModelsBuilder → Models/ModelsBuilder ({name}.Umbraco.Models)");
            table.AddRow($"[green]{name}.Frontend/[/]", $"Vue 3 custom elements for Razor views → wwwroot/dist\n(<{ElementSafe(name)}-hello-world> ready to use)");
            table.AddRow($"[green]{name}.BackofficeExtensions/[/]", $"Backoffice entry point → App_Plugins ({name.ToLowerInvariant()}.extensions),\n@umbraco-cms/backoffice ^{umbMajor}.0.0");
            table.AddRow("[green]AGENTS.md + CLAUDE.md[/]", "Project guide (structure, non-negotiable rules, ViewComponent pattern);\nCLAUDE.md points to AGENTS.md");
            table.AddRow("[green]UMBRACO-RULES.md[/]", "The ten project rules, short form");
            if (flavor.UsesMcp)
                table.AddRow("[green].mcp.json[/]", $"Umbraco MCP server (@umbraco-cms/mcp-dev@{umbMajor});\nMCPUSER api user auto-created on first local boot");
            if (flavor.UsesCli)
                table.AddRow($"[green]{AgentTools.SkillPath}[/]", "Agent skill for bellaboot drive (the CLI way into Umbraco);\nMCPUSER api user auto-created on first local boot");
            AnsiConsole.Write(table);

            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine("[bold]Next steps[/]");
            AnsiConsole.MarkupLine($"  [grey]cd {name}\\{name}.Umbraco && dotnet run[/]   first boot installs the DB + runs the migration plan");
            AnsiConsole.MarkupLine($"  [grey]cd {name}\\{name}.Frontend && npm install && npm run watch[/]");
            AnsiConsole.MarkupLine($"  [grey]cd {name}\\{name}.BackofficeExtensions && npm install && npm run watch[/]");

            return 0;
        });

        return command;
    }

    // my-project → My.Project: split on anything that isn't a letter/digit, capitalize each
    // segment. Returns null when a segment would start with a digit (invalid namespace).
    internal static string? NormalizeName(string raw)
    {
        var segments = Regex.Split(raw, "[^A-Za-z0-9]+")
            .Where(s => s.Length > 0)
            .ToArray();
        if (segments.Length == 0 || segments.Any(s => char.IsDigit(s[0])))
            return null;

        return string.Join('.', segments.Select(s => char.ToUpperInvariant(s[0]) + s[1..]));
    }

    internal static string? ExtractMajor(string? version)
    {
        if (version is null)
            return null;
        var match = Regex.Match(version, @"^\d+");
        return match.Success ? match.Value : null;
    }

    private static string? FindUmbracoCsproj(string umbracoDir) =>
        Directory.Exists(umbracoDir)
            ? Directory.GetFiles(umbracoDir, "*.csproj").FirstOrDefault()
            : null;

    internal static void ConfigureModelsBuilder(string umbracoDir, string name)
    {
        var path = Path.Combine(umbracoDir, "appsettings.Development.json");
        if (!File.Exists(path))
        {
            AnsiConsole.MarkupLine("[yellow]Warning:[/] appsettings.Development.json not found — configure ModelsBuilder manually.");
            return;
        }

        var json = JsonNode.Parse(File.ReadAllText(path))!;
        var umbraco = json["Umbraco"] ??= new JsonObject();
        var cms = umbraco["CMS"] ??= new JsonObject();
        var modelsBuilder = cms["ModelsBuilder"] ??= new JsonObject();
        modelsBuilder["ModelsMode"] = "SourceCodeAuto";
        modelsBuilder["ModelsDirectory"] = "~/Models/ModelsBuilder";
        modelsBuilder["ModelsNamespace"] = $"{name}.Umbraco.Models";

        File.WriteAllText(path, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new System.Text.UTF8Encoding(false));
    }

    internal static void WriteCommandmentsCode(string name, string umbracoDir)
    {
        var composers = Path.Combine(umbracoDir, "Composers");
        var services = Path.Combine(umbracoDir, "Services");
        var migrations = Path.Combine(umbracoDir, "Migrations");
        var notifications = Path.Combine(umbracoDir, "Notifications");
        Directory.CreateDirectory(composers);
        Directory.CreateDirectory(services);
        Directory.CreateDirectory(migrations);
        Directory.CreateDirectory(notifications);

        WriteFile(composers, "ProjectComposer.cs", T("Umbraco.ProjectComposer.cs").Tok(name));
        WriteFile(services, "DataTypeOrganizationService.cs", T("Umbraco.DataTypeOrganizationService.cs").Tok(name));
        WriteFile(migrations, "ProjectMigrationPlan.cs", T("Umbraco.ProjectMigrationPlan.cs").Tok(name));
        WriteFile(migrations, "CreateDocumentTypeFolders.cs", T("Umbraco.CreateDocumentTypeFolders.cs").Tok(name));
        WriteFile(migrations, "CreateSiteRootDocumentType.cs", T("Umbraco.CreateSiteRootDocumentType.cs").Tok(name));
        WriteFile(migrations, "CreateWwwContent.cs", T("Umbraco.CreateWwwContent.cs").Tok(name));
        WriteFile(migrations, "OrganizeDataTypes.cs", T("Umbraco.OrganizeDataTypes.cs").Tok(name));
        WriteFile(notifications, "DataTypeSavedHandler.cs", T("Umbraco.DataTypeSavedHandler.cs").Tok(name));
        WriteFile(notifications, "McpApiUserHandler.cs", T("Umbraco.McpApiUserHandler.cs").Tok(name));
    }

    internal static void WriteAgentToolsAndRules(string name, string umbMajor, string projectRoot, string umbracoDir, ProjectFlavor flavor)
    {
        if (flavor.UsesMcp)
        {
            var umbracoUrl = Workspace.GetInstanceHttpsUrl(umbracoDir) ?? "https://localhost:44300";
            WriteFile(projectRoot, ".mcp.json",
                T("McpJson.json").With("{umbMajor}", umbMajor).With("{umbracoUrl}", umbracoUrl));
        }

        if (flavor.UsesCli)
        {
            var skill = Path.Combine(projectRoot, AgentTools.SkillPath);
            if (File.Exists(skill))
                AnsiConsole.MarkupLine($"[yellow]{AgentTools.SkillPath} already exists[/] — skipped.");
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(skill)!);
                WriteFile(projectRoot, AgentTools.SkillPath, TemplateLoader.Load("Drive.skill.SKILL.md"));
            }
        }

        WriteFile(projectRoot, ".gitleaksignore", T("GitleaksIgnore.txt", flavor).Tok(name, flavor));
        WriteFile(projectRoot, "UMBRACO-RULES.md", T("UmbracoRules.md", flavor).Tok(name, flavor));
    }

    // AGENTS.md is the primary guide (Copilot reads it); CLAUDE.md only points to it.
    // Existing files are kept — an adapted repo may already have its own.
    internal static void WriteAgentDocs(string name, string projectRoot, ProjectFlavor flavor)
    {
        foreach (var (file, template) in new[] { ("AGENTS.md", "AgentsMd.md"), ("CLAUDE.md", "ClaudeMd.md") })
        {
            if (File.Exists(Path.Combine(projectRoot, file)))
            {
                AnsiConsole.MarkupLine($"[yellow]{file} already exists[/] — skipped.");
                continue;
            }
            WriteFile(projectRoot, file, T(template, flavor).Tok(name, flavor));
        }
    }

    internal static void WriteFrontend(string name, string projectRoot)
    {
        var dir = Path.Combine(projectRoot, $"{name}.Frontend");
        Directory.CreateDirectory(Path.Combine(dir, "src", "components"));

        WriteFile(dir, "package.json", T("Frontend.PackageJson.json").Tok(name));
        WriteFile(dir, "vite.config.ts", T("Frontend.ViteConfig.ts").Tok(name));
        WriteFile(dir, "tsconfig.json", T("Frontend.TsConfig.json"));
        WriteFile(dir, $"{name}.Frontend.esproj", T("Esproj.xml"));
        WriteFile(dir, ".gitignore", T("Gitignore.txt"));
        WriteFile(Path.Combine(dir, "src"), "main.ts", T("Frontend.MainTs.ts").Tok(name));
        WriteFile(Path.Combine(dir, "src"), "site.css", T("Frontend.SiteCss.css").Tok(name));
        WriteFile(Path.Combine(dir, "src"), "env.d.ts", T("Frontend.EnvDts.ts"));
        // Template is named HelloWorldCe.vue because MSBuild treats ".ce" as a culture suffix
        WriteFile(Path.Combine(dir, "src", "components"), "HelloWorld.ce.vue", T("Frontend.HelloWorldCe.vue"));
    }

    internal static void WriteBackoffice(string name, string umbMajor, string projectRoot)
    {
        var dir = Path.Combine(projectRoot, $"{name}.BackofficeExtensions");
        Directory.CreateDirectory(Path.Combine(dir, "src"));
        Directory.CreateDirectory(Path.Combine(dir, "public"));

        WriteFile(dir, "package.json", T("Backoffice.PackageJson.json").Tok(name).With("{umbMajor}", umbMajor));
        WriteFile(dir, "vite.config.ts", T("Backoffice.ViteConfig.ts").Tok(name));
        WriteFile(dir, "tsconfig.json", T("Backoffice.TsConfig.json"));
        WriteFile(dir, $"{name}.BackofficeExtensions.esproj", T("Esproj.xml"));
        WriteFile(dir, ".gitignore", T("Gitignore.txt"));
        WriteFile(Path.Combine(dir, "src"), "index.ts", T("Backoffice.IndexTs.ts").Tok(name));
        WriteFile(Path.Combine(dir, "public"), "umbraco-package.json", T("Backoffice.UmbracoPackage.json").Tok(name));
    }

    // BOM-less: vite's PostCSS config lookup JSON.parses package.json and rejects a BOM
    internal static void WriteFile(string dir, string filename, string content) =>
        File.WriteAllText(Path.Combine(dir, filename), content, new System.Text.UTF8Encoding(false));

    private static string T(string templateName) =>
        TemplateLoader.Load($"Project.{templateName}");

    // Resolves <!--#local--> / <!--#cloud--> / <!--#cloud-commit--> / <!--#cloud-ci--> / <!--#mcp--> / <!--#cli--> sections
    private static string T(string templateName, ProjectFlavor flavor)
    {
        var content = T(templateName);
        foreach (var marker in ProjectFlavor.AllVariants)
        {
            content = flavor.Variants.Contains(marker)
                ? Regex.Replace(content, $@"(?m)^[ \t]*<!--[#/]{marker}-->\r?\n?", "")
                : Regex.Replace(content, $@"(?ms)^[ \t]*<!--#{marker}-->.*?<!--/{marker}-->\r?\n?", "");
        }
        return content;
    }

    private static string ElementSafe(string name) =>
        string.Concat(name.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    private static string Tok(this string content, string name, ProjectFlavor? flavor = null) =>
        content
            .With("{src}", flavor?.Src ?? "")
            .With("{name}", name)
            .With("{namelower}", name.ToLowerInvariant())
            .With("{el}", ElementSafe(name));

    private static string With(this string s, string token, string value) =>
        s.Replace(token, value);
}

// Where a project's parts live and which template variant sections apply:
// new project → repo root, local (uSync); adapt → src/ of an Umbraco Cloud repo (Deploy).
// mcp / cli: how agents reach the running site — .mcp.json, bellaboot drive, or both.
internal sealed record ProjectFlavor(string Src, string[] Variants)
{
    public static readonly string[] AllVariants = ["local", "cloud", "cloud-commit", "cloud-ci", "mcp", "cli"];
    public static ProjectFlavor Local(string agentTools) => new("", ["local", .. AgentTools.Variants(agentTools)]);
    public static ProjectFlavor Cloud(bool commitAssets, string agentTools) =>
        new("src/", ["cloud", commitAssets ? "cloud-commit" : "cloud-ci", .. AgentTools.Variants(agentTools)]);

    public bool UsesMcp => Variants.Contains("mcp");
    public bool UsesCli => Variants.Contains("cli");
}

internal static class AgentTools
{
    public const string SkillPath = ".claude/skills/bellaboot-drive/SKILL.md";

    public static Option<string> Option()
    {
        var option = new Option<string>("--agent-tools")
        {
            HelpName = "mcp|cli|both",
            Description = "How AI agents reach the running site: mcp (.mcp.json, Umbraco's MCP server), cli (bellaboot drive + agent skill) or both",
            DefaultValueFactory = _ => "both",
        };
        option.AcceptOnlyFromAmong("mcp", "cli", "both");
        return option;
    }

    public static string[] Variants(string agentTools) => agentTools == "both" ? ["mcp", "cli"] : [agentTools];
}
