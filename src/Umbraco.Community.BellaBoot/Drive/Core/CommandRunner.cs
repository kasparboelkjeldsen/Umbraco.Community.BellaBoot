using System.CommandLine;
using System.Text.Json.Nodes;

namespace Umbraco.Community.BellaBoot.Drive.Core;

public static class CommandRunner
{
    /// <summary>
    /// Use this instead of Command.SetAction for every command that does work.
    /// Sets Output.Compact from GlobalOptions, runs the action, maps CliException/ApiException
    /// to Output.Error + its ExitCode, any other exception to Output.Error + ExitCodes.ApiError
    /// (stack trace only with --verbose).
    /// </summary>
    public static void SetRunner(this Command command, Func<ParseResult, CancellationToken, Task<int>> action)
    {
        command.SetAction(async (parseResult, ct) =>
        {
            Output.Compact = TryGet(parseResult, GlobalOptions.Compact);
            var verbose = TryGet(parseResult, GlobalOptions.Verbose);
            try
            {
                return await action(parseResult, ct);
            }
            catch (ApiException e)
            {
                Output.Error(e.Message, e.StatusCode, e.Details);
                return e.ExitCode;
            }
            catch (CliException e)
            {
                Output.Error(e.Message, null, e.Details);
                return e.ExitCode;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Output.Error("Cancelled.");
                return ExitCodes.ApiError;
            }
            catch (Exception e)
            {
                var details = verbose
                    ? new JsonObject { ["exception"] = e.GetType().FullName, ["stackTrace"] = e.ToString() }
                    : null;
                Output.Error($"{e.GetType().Name}: {e.Message}", null, details);
                return ExitCodes.ApiError;
            }
        });
    }

    private static bool TryGet(ParseResult parseResult, Option<bool> option)
    {
        try { return parseResult.GetValue(option); }
        catch (InvalidOperationException) { return false; }
        catch (ArgumentException) { return false; }
    }
}
