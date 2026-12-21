using System.CommandLine;
using System.CommandLine.Help;
using Spectre.Console;

namespace Umbraco.Community.BellaBoot.Commands;

public static class HelpCommand
{
    private const string Tagline = "Umbraco package & site project scaffolding CLI (Umbraco 17.5–19)";

    private static readonly string[] Notes =
    [
        "Versions: [version] accepts Latest, LTS, a major (19), a minor (17.8), an exact version (17.8.2) or a prerelease. Resolved via releases.umbraco.com (NuGet fallback); below 17.5 is rejected; omit it on target/nuget to pick from a list.",
        "Packages: new package, then target/nuget/generate/publish/list/dist-usync/delete from the package root; AGENTS.md in the package says how to run the test instance and extension watcher.",
        "Site solutions: new project, or adapt for an Umbraco Cloud repo. These run with dotnet run + npm run watch; their AGENTS.md describes them.",
        "bellaboot <command> --help shows one command in full.",
    ];

    public static IEnumerable<Command> Build(RootCommand root)
    {
        var plainOpt = new Option<bool>("--plain")
        {
            Description = "Plain text with every option described — for AI agents and scripts",
        };

        var help = new Command("help", "Show the command reference");
        help.Options.Add(plainOpt);
        help.SetAction(parseResult =>
        {
            if (parseResult.GetValue(plainOpt)) WritePlain(root);
            else WriteTable(root);
            return 0;
        });

        var aiHelp = new Command("ai-help", "Alias of help --plain (kept for AGENTS.md files from older scaffolds)") { Hidden = true };
        aiHelp.SetAction(_ =>
        {
            WritePlain(root);
            return 0;
        });

        return [help, aiHelp];
    }

    public static void WriteTable(RootCommand root)
    {
        AnsiConsole.Write(new FigletText("BellaBoot").Color(Color.HotPink));
        AnsiConsole.MarkupLine($"[bold]{Markup.Escape(Tagline)}[/]");
        AnsiConsole.WriteLine();

        var table = new Table()
            .Border(TableBorder.Rounded)
            .BorderColor(Color.HotPink)
            .AddColumn("[bold]Command[/]")
            .AddColumn("[bold]Description[/]")
            .AddColumn("[bold]Options[/]");

        foreach (var (path, command) in Leaves(root))
        {
            var names = string.Join(" [grey]|[/] ", new[] { path }.Concat(command.Aliases).Select(n => $"[green]{Markup.Escape(n)}[/]"));
            var args = string.Join(" ", command.Arguments.Where(a => !a.Hidden).Select(ArgumentUsage));
            var options = string.Join(",\n", VisibleOptions(command).Select(o => OptionUsage(o, includeValue: false)));
            table.AddRow(
                args.Length == 0 ? names : $"{names} [grey]{Markup.Escape(args)}[/]",
                Markup.Escape(command.Description ?? ""),
                $"[grey]{Markup.Escape(options)}[/]");
        }

        AnsiConsole.Write(table);
        AnsiConsole.WriteLine();
        foreach (var note in Notes)
            AnsiConsole.MarkupLine($"[grey]{Markup.Escape(note)}[/]");
    }

    private static void WritePlain(RootCommand root)
    {
        AnsiConsole.Profile.Width = 4096;
        var lines = new List<string>
        {
            $"BellaBoot — {Tagline}",
            "dotnet tool install -g Umbraco.Community.BellaBoot",
            "",
        };
        lines.AddRange(Notes);
        lines.Add("");

        foreach (var (path, command) in Leaves(root))
        {
            var args = command.Arguments.Where(a => !a.Hidden).ToList();
            var usage = string.Join(" ", new[] { $"bellaboot {path}" }.Concat(args.Select(ArgumentUsage)));
            var aliases = command.Aliases.Count > 0 ? $"   (alias: {string.Join(", ", command.Aliases)})" : "";
            lines.Add(usage + aliases);
            lines.Add($"  {command.Description}");
            var rows = args.Select(a => (Usage: ArgumentUsage(a), a.Description))
                .Concat(VisibleOptions(command).Select(o => (Usage: OptionUsage(o, includeValue: true), o.Description)))
                .ToList();
            var width = rows.Count == 0 ? 0 : rows.Max(r => r.Usage.Length);
            foreach (var (rowUsage, description) in rows)
                lines.Add($"  {rowUsage.PadRight(width)}  {description}");
            lines.Add("");
        }

        foreach (var line in lines)
            AnsiConsole.WriteLine(line);
    }

    private static IEnumerable<(string Path, Command Command)> Leaves(Command parent, string prefix = "")
    {
        foreach (var command in parent.Subcommands.Where(c => !c.Hidden && c.Name != "help"))
        {
            var path = prefix + command.Name;
            if (command.Subcommands.Count > 0)
                foreach (var leaf in Leaves(command, path + " ")) yield return leaf;
            else
                yield return (path, command);
        }
    }

    private static IEnumerable<Option> VisibleOptions(Command command) =>
        command.Options.Where(o => !o.Hidden && o is not HelpOption && o is not VersionOption);

    private static string ArgumentUsage(Argument argument) =>
        argument.Arity.MinimumNumberOfValues == 0 ? $"[{argument.Name}]" : $"<{argument.Name}>";

    private static string OptionUsage(Option option, bool includeValue)
    {
        var names = string.Join("|", new[] { option.Name }.Concat(option.Aliases));
        if (!includeValue || option.ValueType == typeof(bool)) return names;
        return $"{names} <{option.HelpName ?? option.Name.TrimStart('-')}>";
    }
}
