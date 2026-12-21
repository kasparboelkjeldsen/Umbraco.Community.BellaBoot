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
foreach (var command in HelpCommand.Build(root))
    root.Subcommands.Add(command);

root.SetAction((_) =>
{
    HelpCommand.WriteTable(root);
    return 0;
});

return root.Parse(args).Invoke();
