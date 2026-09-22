using System.CommandLine;
using Spectre.Console;

namespace Umbraco.Community.BellaBoot.Commands;

public static class HelpCommand
{
    public static Command Build()
    {
        var command = new Command("help", "Show command reference");
        command.SetAction((_) =>
        {
            AnsiConsole.Write(new FigletText("BellaBoot").Color(Color.HotPink));
            AnsiConsole.MarkupLine("[bold]Umbraco Bellissima package & site project scaffolding CLI[/]");
            AnsiConsole.WriteLine();

            var table = new Table()
                .Border(TableBorder.Rounded)
                .BorderColor(Color.HotPink)
                .AddColumn("[bold]Command[/]")
                .AddColumn("[bold]Description[/]")
                .AddColumn("[bold]Key options[/]");

            table.AddRow(
                "[green]new package[/] [grey]<name>[/]",
                "Scaffold a new package project\n(--backend-only skips the frontend)",
                "[grey]--output -o, --author,\n--backend-only -b[/]");

            table.AddRow(
                "[green]new project[/] [grey]<name> [[version]][/]",
                "Scaffold a full Umbraco site project:\nsite + Vue frontend + backoffice extensions,\ncommandments migration plan, uSync",
                "[grey]--output -o, --email,\n--password, --friendly-name[/]");

            table.AddRow(
                "[green]target[/] [grey][[version]][/]",
                "Spin up an Umbraco test instance\nwith uSync + backend reference",
                "[grey]--output -o, --models-mode -mm[/]");

            table.AddRow(
                "[green]nuget[/] [grey][[version]][/]",
                "Bump backend version, pack locally,\nspin up Umbraco with the package installed",
                "[grey]--output -o, --models-mode -mm[/]");

            table.AddRow(
                "[green]dev[/] [grey][[version]][/]",
                "dotnet watch + vite watch against a live\nUmbraco instance; regenerates the API client\non contract changes; filtered event log",
                "[grey]--frontend-only -f, --verbose -v,\n--no-generate, --open, --output -o[/]");

            table.AddRow(
                "[green]generate[/] [grey][[version]][/]",
                "Regenerate the typed API client from a\nrunning instance's OpenAPI spec",
                "[grey]--output -o[/]");

            table.AddRow(
                "[green]list[/] [grey]|[/] [green]ls[/]",
                "List Umbraco test instances\nwith version, type and size",
                "[grey]--output -o[/]");

            table.AddRow(
                "[green]dist-usync[/] [grey][[source]][/]",
                "Copy a uSync folder (newest by default)\nto all other Umbraco instances",
                "[grey]--output -o[/]");

            table.AddRow(
                "[green]delete[/] [grey]|[/] [green]del[/] [grey]<version>[/]",
                "Remove a target Umbraco instance\nand its nuget variant from disk and solution",
                "[grey]--yes -y, --output -o[/]");

            AnsiConsole.Write(table);
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine("[grey]version[/] accepts [grey]Latest[/], [grey]LTS[/], or a semver string such as [grey]17.3.5[/]");
            AnsiConsole.MarkupLine("Run [grey]bellaboot ai-help[/] for an AI-agent-oriented summary.");

            return 0;
        });

        return command;
    }
}
