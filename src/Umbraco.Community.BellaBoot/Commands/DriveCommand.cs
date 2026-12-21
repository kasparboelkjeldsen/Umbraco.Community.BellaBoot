using System.CommandLine;
using Umbraco.Community.BellaBoot.Drive.Commands;
using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Commands;

public static class DriveCommand
{
    private static readonly string[] Notes =
    [
        "Output: stdout is JSON only; errors are JSON on stderr. Exit codes: 0 ok, 1 API error, 2 usage/config, 3 auth, 4 not found.",
        "Connection: flags > explicit --profile > UMBRACO_BASE_URL/UMBRACO_CLIENT_ID/UMBRACO_CLIENT_SECRET (env or ./.env) > BELLADRIVE_PROFILE > the BellaBoot site project you are in (no setup, the site must be running) > active profile.",
        "Pick a command: use the curated ones first; then tool list/describe/call (Umbraco's official MCP tools, needs Node); then ops/call/api for any Management API operation.",
        "Values: <ref> is a GUID or a name path like \"WWW/About us\". JSON options take inline JSON, @file.json or - for stdin.",
    ];

    public static Command Build()
    {
        var drive = new Command("drive", "Drive a running Umbraco site through the Management API: content, schema, media, files and every official MCP tool. See: bellaboot drive help");
        GlobalOptions.AddTo(drive);

        Command[] commands =
        [
            StatusCommand.Build(), LoginCommand.Build(), ProfileCommand.Build(),
            DocTypeCommand.Build(), DataTypeCommand.Build(), TemplateCommand.Build(), SchemaCommand.Build(),
            ContentCommand.Build(), MediaCommand.Build(), DictionaryCommand.Build(), LanguageCommand.Build(),
            FileCommand.Build(), WebhookCommand.Build(),
            ToolCommand.Build(), OpsCommand.Build(), CallCommand.Build(), ApiCommand.Build(),
            SkillCommand.Build(),
        ];
        foreach (var command in commands)
            drive.Subcommands.Add(command);

        var scope = new HelpScope(drive, "bellaboot drive", "Drive a running Umbraco site from the command line", Notes);
        drive.Subcommands.Add(HelpCommand.Build(scope));
        drive.SetAction(_ =>
        {
            HelpCommand.WriteTable(scope);
            return 0;
        });
        return drive;
    }
}
