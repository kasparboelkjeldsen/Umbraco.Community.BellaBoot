using System.CommandLine;
using Umbraco.Community.BellaBoot.Commands;

var root = new RootCommand("BellaBoot — Umbraco package & site project scaffolding (Umbraco 17.5–19)");

root.Subcommands.Add(NewCommand.Build());
root.Subcommands.Add(AdaptCommand.Build());
root.Subcommands.Add(TargetCommand.Build());
root.Subcommands.Add(NuGetCommand.Build());
root.Subcommands.Add(DevCommand.Build());
root.Subcommands.Add(GenerateCommand.Build());
root.Subcommands.Add(PublishCommand.Build());
root.Subcommands.Add(ListCommand.Build());
root.Subcommands.Add(DistUsyncCommand.Build());
root.Subcommands.Add(DeleteCommand.Build());
root.Subcommands.Add(DriveCommand.Build());

var help = HelpCommand.TopLevel(root);
root.Subcommands.Add(HelpCommand.Build(help));
root.Subcommands.Add(HelpCommand.BuildAiHelp(help));

root.SetAction((_) =>
{
    HelpCommand.WriteTable(help);
    return 0;
});

// "@file" is drive's own convention for JSON options, so response files are off.
return root.Parse(args, new ParserConfiguration { ResponseFileTokenReplacer = null }).Invoke();
