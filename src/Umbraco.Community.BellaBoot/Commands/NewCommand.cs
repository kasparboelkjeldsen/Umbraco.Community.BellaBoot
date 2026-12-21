using System.CommandLine;
using System.Text.RegularExpressions;
using Spectre.Console;

namespace Umbraco.Community.BellaBoot.Commands;

public static class NewCommand
{
    public static Command Build()
    {
        var command = new Command("new", "Scaffold a new Umbraco Bellissima package or site project");
        command.Subcommands.Add(BuildPackage());
        command.Subcommands.Add(NewProjectCommand.Build());
        return command;
    }

    private static Command BuildPackage()
    {
        var nameArg = new Argument<string>("name")
        {
            Description = "Package name (e.g. MyPackage or Umbraco.Community.MyPackage)",
        };
        var outputOpt = new Option<string?>("--output", "-o")
        {
            Description = "Target directory (defaults to current directory)",
        };
        var authorOpt = new Option<string?>("--author")
        {
            Description = "Package author name",
        };
        var backendOnlyOpt = new Option<bool>("--backend-only", "-b")
        {
            Description = "No backoffice UI — scaffold only the backend NuGet package",
        };

        var command = new Command("package", "Scaffold a new Umbraco Bellissima package project");
        command.Arguments.Add(nameArg);
        command.Options.Add(outputOpt);
        command.Options.Add(authorOpt);
        command.Options.Add(backendOnlyOpt);

        command.SetAction((parseResult) =>
        {
            var name = parseResult.GetValue(nameArg)!;
            var outputPath = parseResult.GetValue(outputOpt);
            var author = parseResult.GetValue(authorOpt) ?? string.Empty;
            var frontend = !parseResult.GetValue(backendOnlyOpt);

            AnsiConsole.Write(new FigletText("BellaBoot").Color(Color.HotPink));
            AnsiConsole.MarkupLine($"Scaffolding [bold green]{name}[/]{(frontend ? "" : " [grey](backend only)[/]")}");
            AnsiConsole.WriteLine();

            var targetDir = string.IsNullOrEmpty(outputPath)
                ? Directory.GetCurrentDirectory()
                : Path.GetFullPath(outputPath);

            var backendDir = Path.Combine(targetDir, $"{name}.Backend");
            var extensionDir = Path.Combine(targetDir, $"{name}.Extension");

            if (Directory.Exists(backendDir))
            {
                AnsiConsole.MarkupLine($"[red]Error:[/] [grey]{backendDir}[/] already exists.");
                return 1;
            }

            ScaffoldBackend(name, author, backendDir, frontend);
            if (frontend)
                ScaffoldExtension(name, extensionDir);

            WriteFile(targetDir, $"{name}.slnx",
                T("Solution.slnx", frontend).With("{name}", name));

            WriteAgentDocs(name, targetDir, frontend);

            var table = new Table()
                .Border(TableBorder.Rounded)
                .BorderColor(Color.HotPink)
                .AddColumn("[bold]Created[/]")
                .AddColumn("[bold]Notes[/]");

            table.AddRow($"[green]{name}.slnx[/]", "Solution file");
            if (frontend)
            {
                table.AddRow($"[green]{name}.Backend/[/]", "net10.0 + net11.0 NuGet package (Umbraco 17.5–19), example API + swagger doc, ui/ as pack output");
                table.AddRow($"[green]{name}.Extension/[/]", "Vite + TypeScript, example section calling the API, outputs to Backend/ui/");
            }
            else
            {
                table.AddRow($"[green]{name}.Backend/[/]", "net10.0 + net11.0 NuGet package (Umbraco 17.5–19), composer + example service, appsettings schema");
            }
            table.AddRow("[green]AGENTS.md + CLAUDE.md[/]", "Project guide for AI agents and humans");

            AnsiConsole.Write(table);
            AnsiConsole.WriteLine();
            if (frontend)
            {
                AnsiConsole.MarkupLine($"[grey]cd {name}.Extension && npm install && npm run build[/]");
                AnsiConsole.MarkupLine("Run [grey]bellaboot target[/] to spin up an Umbraco test instance; AGENTS.md describes how to run it.");
                AnsiConsole.MarkupLine($"[grey]The example section appears after enabling it for your user group (Users > Groups).[/]");
            }
            else
            {
                AnsiConsole.MarkupLine("Run [grey]bellaboot target[/] to spin up an Umbraco test instance; AGENTS.md describes how to run it.");
            }

            return 0;
        });

        return command;
    }

    // -------------------------------------------------------------------------
    // Backend
    // -------------------------------------------------------------------------

    private static void ScaffoldBackend(string name, string author, string backendDir, bool frontend)
    {
        var msBuildName = MsBuildSafe(name);
        var ns = NamespaceSafe(name);

        Directory.CreateDirectory(backendDir);
        Directory.CreateDirectory(Path.Combine(backendDir, "buildTransitive"));
        Directory.CreateDirectory(Path.Combine(backendDir, "Composers"));
        Directory.CreateDirectory(Path.Combine(backendDir, "Services", "Implementation"));
        Directory.CreateDirectory(Path.Combine(backendDir, "Constants"));
        Directory.CreateDirectory(Path.Combine(backendDir, "Models"));
        Directory.CreateDirectory(Path.Combine(backendDir, "Helpers"));

        WriteFile(backendDir, $"{name}.Backend.csproj",
            T("Backend.Csproj.xml", frontend).With("{name}", name).With("{author}", author));

        WriteFile(backendDir, $"appsettings-schema.{name}.json",
            T("Backend.Schema.json").With("{name}", name));

        WriteFile(backendDir, "README.md", $"# {name}\n");

        WriteFile(Path.Combine(backendDir, "buildTransitive"), $"{name}.props",
            T("Backend.Props.xml").With("{name}", name));

        WriteFile(Path.Combine(backendDir, "Composers"), "ServiceComposer.cs",
            T("Backend.ServiceComposer.cs").With("{ns}", ns));

        WriteFile(Path.Combine(backendDir, "Services"), "IExampleService.cs",
            T("Backend.IExampleService.cs").With("{ns}", ns));

        WriteFile(Path.Combine(backendDir, "Services", "Implementation"), "ExampleService.cs",
            T("Backend.ExampleService.cs").With("{ns}", ns));

        if (!frontend)
            return;

        Directory.CreateDirectory(Path.Combine(backendDir, "ui"));
        Directory.CreateDirectory(Path.Combine(backendDir, "Controllers"));

        WriteFile(Path.Combine(backendDir, "buildTransitive"), $"{name}.targets",
            T("Backend.Targets.xml").With("{mb}", msBuildName).With("{name}", name).With("{namelower}", name.ToLowerInvariant()));

        WriteFile(Path.Combine(backendDir, "ui"), "umbraco-package.json",
            T("Backend.UmbracoPackage.json").With("{name}", name).With("{namelower}", name.ToLowerInvariant()));

        WriteFile(Path.Combine(backendDir, "Composers"), "SwaggerComposer.cs",
            T("Backend.SwaggerComposer.cs").With("{ns}", ns).With("{name}", name));

        WriteFile(Path.Combine(backendDir, "Controllers"), "ExampleController.cs",
            T("Backend.ExampleController.cs").With("{ns}", ns).With("{name}", name).With("{namelower}", name.ToLowerInvariant()));
    }

    // -------------------------------------------------------------------------
    // Extension
    // -------------------------------------------------------------------------

    private static void ScaffoldExtension(string name, string extensionDir)
    {
        var el = ElementSafe(name);

        Directory.CreateDirectory(extensionDir);
        Directory.CreateDirectory(Path.Combine(extensionDir, "src", "elements"));
        Directory.CreateDirectory(Path.Combine(extensionDir, "public"));

        WriteFile(extensionDir, "package.json",
            T("Extension.PackageJson.json").With("{namelower}", name.ToLowerInvariant()));

        WriteFile(extensionDir, "vite.config.ts",
            T("Extension.ViteConfig.ts").With("{name}", name));

        WriteFile(extensionDir, "tsconfig.json",
            T("Extension.TsConfig.json"));

        WriteFile(extensionDir, $"{name}.Extension.esproj",
            T("Extension.Esproj.xml"));

        WriteFile(extensionDir, ".gitignore",
            T("Extension.Gitignore.txt"));

        WriteFile(extensionDir, "openapi-ts.config.js",
            T("Extension.OpenApiTsConfig.js").With("{name}", name));

        WriteFile(Path.Combine(extensionDir, "src"), "index.ts",
            T("Extension.Index.ts").With("{name}", name).With("{el}", el));

        WriteFile(Path.Combine(extensionDir, "src", "elements"), "section-view.ts",
            T("Extension.SectionView.ts").With("{name}", name).With("{namelower}", name.ToLowerInvariant()).With("{el}", el));

        WriteFile(Path.Combine(extensionDir, "public"), "umbraco-package.json",
            T("Backend.UmbracoPackage.json").With("{name}", name).With("{namelower}", name.ToLowerInvariant()));
    }

    private static void WriteAgentDocs(string name, string targetDir, bool frontend)
    {
        foreach (var (file, template) in new[] { ("AGENTS.md", "AgentsMd.md"), ("CLAUDE.md", "ClaudeMd.md") })
        {
            if (File.Exists(Path.Combine(targetDir, file)))
            {
                AnsiConsole.MarkupLine($"[yellow]{file} already exists[/] — skipped.");
                continue;
            }
            WriteFile(targetDir, file, T(template, frontend).With("{name}", name).With("{namelower}", name.ToLowerInvariant()));
        }
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    // BOM-less: vite's PostCSS config lookup JSON.parses package.json and rejects a BOM
    private static void WriteFile(string dir, string filename, string content) =>
        File.WriteAllText(Path.Combine(dir, filename), content, new System.Text.UTF8Encoding(false));

    // Dots and special chars are not valid in MSBuild property/item/target names
    private static string MsBuildSafe(string name) =>
        string.Concat(name.Where(char.IsLetterOrDigit));

    // Dots are valid namespace separators; everything else that isn't a letter/digit becomes _
    private static string NamespaceSafe(string name) =>
        string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c == '.' ? c : '_'));

    // Custom element names allow lowercase letters/digits (dots would be invalid)
    private static string ElementSafe(string name) =>
        MsBuildSafe(name).ToLowerInvariant();

    // Fluent shorthand: T("Backend.Csproj.xml").With("{name}", value)
    private static string T(string templateName) =>
        TemplateLoader.Load(templateName);

    // Overload resolving <!--#frontend--> / <!--#backend-only--> variant sections
    private static string T(string templateName, bool frontend)
    {
        var content = TemplateLoader.Load(templateName);
        content = KeepOrStripSection(content, "frontend", keep: frontend);
        content = KeepOrStripSection(content, "backend-only", keep: !frontend);
        return content;
    }

    private static string KeepOrStripSection(string content, string marker, bool keep) =>
        keep
            ? Regex.Replace(content, $@"(?m)^[ \t]*<!--[#/]{marker}-->\r?\n?", "")
            : Regex.Replace(content, $@"(?ms)^[ \t]*<!--#{marker}-->.*?<!--/{marker}-->\r?\n?", "");
}

file static class StringExtensions
{
    public static string With(this string s, string token, string value) =>
        s.Replace(token, value);
}
