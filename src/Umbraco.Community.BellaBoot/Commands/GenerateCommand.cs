using System.CommandLine;
using System.Net;
using Spectre.Console;

namespace Umbraco.Community.BellaBoot.Commands;

public static class GenerateCommand
{
    public static Command Build()
    {
        var versionArg = new Argument<string?>("version")
        {
            Description = "Umbraco instance to read the OpenAPI spec from (e.g. 17.3.5). Defaults to latest or prompts if multiple exist.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var outputOpt = new Option<string?>("--output", "-o")
        {
            Description = "Package root directory (defaults to current directory)",
        };

        var command = new Command("generate", "Regenerate the typed API client from a running Umbraco instance's OpenAPI spec");
        command.Arguments.Add(versionArg);
        command.Options.Add(outputOpt);

        command.SetAction(async (parseResult, ct) =>
        {
            var versionInput = parseResult.GetValue(versionArg);
            var outputPath = parseResult.GetValue(outputOpt);

            AnsiConsole.Write(new FigletText("BellaBoot").Color(Color.HotPink));

            var targetDir = Workspace.ResolveTargetDir(outputPath);

            var extensionDir = Workspace.FindExtensionDir(targetDir);
            if (extensionDir is null)
            {
                AnsiConsole.MarkupLine("[red]Error:[/] No [grey]*.Extension[/] folder found. Run from your package root.");
                return 1;
            }

            if (!Workspace.HasGenerateScript(extensionDir))
            {
                AnsiConsole.MarkupLine("[red]Error:[/] No [grey]generate[/] script in the extension's package.json.");
                AnsiConsole.MarkupLine("Add [grey]\"generate\": \"openapi-ts\"[/] to scripts, [grey]@hey-api/openapi-ts[/] to devDependencies,");
                AnsiConsole.MarkupLine("and an [grey]openapi-ts.config.js[/] — projects scaffolded with BellaBoot 0.3+ include these.");
                return 1;
            }

            var backendCsproj = Workspace.FindBackendCsproj(targetDir);
            var packageName = backendCsproj is not null
                ? Workspace.ReadPackageId(backendCsproj)
                : Path.GetFileName(extensionDir).Replace(".Extension", "");

            var selected = Workspace.ResolveInstance(Path.Combine(targetDir, "Umbraco"), versionInput);
            if (selected is null)
                return 1;

            var instanceDir = Path.Combine(targetDir, "Umbraco", selected);
            var baseUrl = Workspace.GetInstanceHttpsUrl(instanceDir);
            if (baseUrl is null)
            {
                AnsiConsole.MarkupLine($"[red]Error:[/] Could not read [grey]Properties/launchSettings.json[/] in [grey]Umbraco/{selected}[/].");
                return 1;
            }

            var swaggerUrl = Workspace.SwaggerUrl(baseUrl, packageName);
            AnsiConsole.MarkupLine($"  Instance : [cyan]{selected}[/]");
            AnsiConsole.MarkupLine($"  Spec     : [grey]{swaggerUrl}[/]");
            AnsiConsole.WriteLine();

            using var http = Workspace.CreateLocalhostClient(TimeSpan.FromSeconds(8));
            string spec;
            try
            {
                var response = await http.GetAsync(swaggerUrl, ct);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    AnsiConsole.MarkupLine($"[red]Error:[/] Swagger document [grey]{packageName}-api-v1[/] not found on the instance.");
                    AnsiConsole.MarkupLine("Check that the backend's SwaggerComposer registers that document name.");
                    return 1;
                }
                response.EnsureSuccessStatusCode();
                spec = await response.Content.ReadAsStringAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                AnsiConsole.MarkupLine($"[red]Error:[/] Could not reach [grey]{baseUrl}[/] — is the instance running?");
                AnsiConsole.MarkupLine($"Start it with [grey]bellaboot dev {selected}[/] or [grey]cd Umbraco/{selected} && dotnet run[/].");
                return 1;
            }

            var (code, output) = await AnsiConsole.Status()
                .StartAsync("Generating typed client...", async ctx =>
                {
                    ctx.Spinner(Spinner.Known.Dots);
                    return await Workspace.RunNpmGenerateAsync(extensionDir, swaggerUrl, ct);
                });

            if (code != 0)
            {
                AnsiConsole.MarkupLine("[red]openapi-ts failed[/]");
                AnsiConsole.MarkupLine($"[grey]{output}[/]");
                return 1;
            }

            Workspace.WriteSwaggerHash(targetDir, Workspace.Sha256(spec));

            AnsiConsole.MarkupLine($"[bold green]Done![/] Typed client written to [grey]{Path.GetFileName(extensionDir)}/src/api/[/]");
            return 0;
        });

        return command;
    }
}
