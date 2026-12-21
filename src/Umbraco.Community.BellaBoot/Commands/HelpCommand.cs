using System.CommandLine;
using System.CommandLine.Help;
using Spectre.Console;

namespace Umbraco.Community.BellaBoot.Commands;

public sealed record HelpScope(Command Root, string Prefix, string Tagline, string[] Notes);

public static class HelpCommand
{
    private const string Tagline = "Umbraco package & site project scaffolding CLI (Umbraco 17.5–19)";

    private static readonly string[] Notes =
    [
        "Versions: [version] accepts Latest, LTS, a major (19), a minor (17.8), an exact version (17.8.2) or a prerelease. Resolved via releases.umbraco.com (NuGet fallback); below 17.5 is rejected; omit it on target/nuget to pick from a list.",
        "Packages: new package, then target/nuget/generate/publish/list/dist-usync/delete from the package root; AGENTS.md in the package says how to run the test instance and extension watcher.",
        "Site solutions: new project, or adapt for an Umbraco Cloud repo. These run with dotnet run + npm run watch; their AGENTS.md describes them.",
        "Running site: bellaboot drive reads and changes a running Umbraco through the Management API; bellaboot drive help [--plain] lists its commands.",
        "bellaboot <command> --help shows one command in full.",
    ];

    public static HelpScope TopLevel(RootCommand root) => new(root, "bellaboot", Tagline, Notes);

    public static Command Build(HelpScope scope)
    {
        var plainOpt = new Option<bool>("--plain")
        {
            Description = "Plain text with every option described — for AI agents and scripts",
        };

        var help = new Command("help", "Show the command reference");
        help.Options.Add(plainOpt);
        help.SetAction(parseResult =>
        {
            if (parseResult.GetValue(plainOpt)) WritePlain(scope);
            else WriteTable(scope);
            return 0;
        });
        return help;
    }

    public static Command BuildAiHelp(HelpScope scope)
    {
        var aiHelp = new Command("ai-help", "Alias of help --plain (kept for AGENTS.md files from older scaffolds)") { Hidden = true };
        aiHelp.SetAction(_ =>
        {
            WritePlain(scope);
            return 0;
        });
        return aiHelp;
    }

    public static void WriteTable(HelpScope scope)
    {
        AnsiConsole.Write(new FigletText("BellaBoot").Color(Color.HotPink));
        AnsiConsole.MarkupLine($"[bold]{Markup.Escape(scope.Tagline)}[/]");
        AnsiConsole.WriteLine();

        var table = new Table()
            .Border(TableBorder.Rounded)
            .BorderColor(Color.HotPink)
            .AddColumn("[bold]Command[/]")
            .AddColumn("[bold]Description[/]")
            .AddColumn("[bold]Options[/]");

        foreach (var (path, command) in Leaves(scope.Root))
        {
            var names = string.Join(" [grey]|[/] ", new[] { path }.Concat(command.Aliases).Select(n => $"[green]{Markup.Escape(n)}[/]"));
            var args = string.Join(" ", command.Arguments.Where(a => !a.Hidden).Select(ArgumentUsage));
            var options = string.Join(",\n", VisibleOptions(command).Select(o => OptionUsage(o, includeValue: false)));
            table.AddRow(
                args.Length == 0 ? names : $"{names} [grey]{Markup.Escape(args)}[/]",
                Markup.Escape(Summary(command.Description)),
                $"[grey]{Markup.Escape(options)}[/]");
        }

        AnsiConsole.Write(table);
        AnsiConsole.WriteLine();
        foreach (var note in scope.Notes)
            AnsiConsole.MarkupLine($"[grey]{Markup.Escape(note)}[/]");
    }

    private static void WritePlain(HelpScope scope)
    {
        AnsiConsole.Profile.Width = 4096;
        var lines = new List<string>
        {
            $"{scope.Prefix} — {scope.Tagline}",
            "dotnet tool install -g Umbraco.Community.BellaBoot",
            "",
        };
        lines.AddRange(scope.Notes);
        lines.Add("");

        var shared = VisibleOptions(scope.Root).Where(o => o.Recursive).ToList();
        if (shared.Count > 0)
        {
            lines.Add("Options accepted by every command:");
            lines.AddRange(Rows(shared.Select(o => (OptionUsage(o, includeValue: true), o.Description))));
            lines.Add("");
        }

        foreach (var (path, command) in Leaves(scope.Root))
        {
            var args = command.Arguments.Where(a => !a.Hidden).ToList();
            var usage = string.Join(" ", new[] { $"{scope.Prefix} {path}" }.Concat(args.Select(ArgumentUsage)));
            var aliases = command.Aliases.Count > 0 ? $"   (alias: {string.Join(", ", command.Aliases)})" : "";
            lines.Add(usage + aliases);
            lines.Add($"  {command.Description}");
            lines.AddRange(Rows(args.Select(a => (ArgumentUsage(a), a.Description))
                .Concat(VisibleOptions(command).Select(o => (OptionUsage(o, includeValue: true), o.Description)))));
            lines.Add("");
        }

        foreach (var line in lines)
            AnsiConsole.WriteLine(line);
    }

    // Drive commands carry long descriptions with examples; the table shows only the first sentence.
    private static string Summary(string? description) =>
        (description ?? "").Split('\n')[0].Split(". ")[0].TrimEnd('.');

    private static IEnumerable<string> Rows(IEnumerable<(string Usage, string? Description)> source)
    {
        var rows = source.ToList();
        var width = rows.Select(r => r.Usage.Length).DefaultIfEmpty().Max();
        return rows.Select(r => $"  {r.Usage.PadRight(width)}  {r.Description}");
    }

    // A command with its own help (drive) is listed as one row; its help lists the rest.
    private static IEnumerable<(string Path, Command Command)> Leaves(Command parent, string prefix = "")
    {
        foreach (var command in parent.Subcommands.Where(c => !c.Hidden && c.Name != "help"))
        {
            var path = prefix + command.Name;
            if (command.Subcommands.Count > 0 && command.Subcommands.All(c => c.Name != "help"))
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
