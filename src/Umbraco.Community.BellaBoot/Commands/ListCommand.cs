using System.CommandLine;
using Spectre.Console;

namespace Umbraco.Community.BellaBoot.Commands;

public static class ListCommand
{
    public static Command Build()
    {
        var outputOpt = new Option<string?>("--output", "-o")
        {
            Description = "Package root directory (defaults to current directory)",
        };

        var command = new Command("list", "List Umbraco test instances in this package project");
        command.Aliases.Add("ls");
        command.Options.Add(outputOpt);

        command.SetAction((parseResult) =>
        {
            var outputPath = parseResult.GetValue(outputOpt);
            var targetDir = Workspace.ResolveTargetDir(outputPath);
            var umbracoRoot = Path.Combine(targetDir, "Umbraco");

            AnsiConsole.Write(new FigletText("BellaBoot").Color(Color.HotPink));

            var instances = Workspace.ListInstances(umbracoRoot);
            if (instances.Count == 0)
            {
                AnsiConsole.MarkupLine("[yellow]No Umbraco instances found.[/] Run [grey]bellaboot target[/] first.");
                return 0;
            }

            var table = new Table()
                .Border(TableBorder.Rounded)
                .BorderColor(Color.HotPink)
                .AddColumn("[bold]Instance[/]")
                .AddColumn("[bold]Umbraco.Cms[/]")
                .AddColumn("[bold]Type[/]")
                .AddColumn("[bold]uSync[/]")
                .AddColumn("[bold]Size[/]");

            foreach (var name in instances)
            {
                var dir = Path.Combine(umbracoRoot, name);
                var csproj = Directory.GetFiles(dir, "*.csproj").FirstOrDefault();
                var cmsVersion = Workspace.DetectRestoredUmbracoVersion(dir)
                    ?? (csproj is not null ? TargetCommand.ExtractUmbracoVersion(csproj) : null)
                    ?? "?";

                table.AddRow(
                    $"[cyan]{name}[/]",
                    cmsVersion,
                    name.EndsWith("-nuget") ? "local nuget feed" : "project reference",
                    Directory.Exists(Path.Combine(dir, "uSync")) ? "[green]yes[/]" : "[grey]-[/]",
                    FormatSize(DirectorySize(dir)));
            }

            AnsiConsole.Write(table);
            return 0;
        });

        return command;
    }

    private static long DirectorySize(string dir)
    {
        try
        {
            return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                .Sum(f => new FileInfo(f).Length);
        }
        catch
        {
            return -1;
        }
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 0 => "?",
        >= 1024 * 1024 * 1024 => $"{bytes / (1024.0 * 1024 * 1024):F1} GB",
        >= 1024 * 1024 => $"{bytes / (1024.0 * 1024):F0} MB",
        _ => $"{bytes / 1024.0:F0} KB",
    };
}
