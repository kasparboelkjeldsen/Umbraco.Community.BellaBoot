using System.CommandLine;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Spectre.Console;

namespace Umbraco.Community.BellaBoot.Commands;

public static class DevCommand
{
    private static readonly object ConsoleLock = new();

    private static readonly Regex ListeningRegex = new(@"Now listening on:\s*(\S+)", RegexOptions.Compiled);
    private static readonly Regex SerilogRegex = new(@"^\[\d{2}:\d{2}:\d{2}(?:\.\d+)?\s+(\w{3})\]", RegexOptions.Compiled);
    private static readonly Regex ErrorLineRegex = new(@"(?i)\berror\s+[A-Z]+\d+|:\s+error\s|Unhandled exception", RegexOptions.Compiled);
    private static readonly Regex WarnLineRegex = new(@"(?i)\bwarning\s+[A-Z]+\d+", RegexOptions.Compiled);
    private static readonly Regex ViteBuiltRegex = new(@"built in\s+([\d.]+\s*m?s)", RegexOptions.Compiled);

    public static Command Build()
    {
        var versionArg = new Argument<string?>("version")
        {
            Description = "Umbraco target folder to use (e.g. 17.3.5). Defaults to latest or prompts if multiple exist.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var frontendOnlyOpt = new Option<bool>("--frontend-only", "-f")
        {
            Description = "Only run vite watch — skip dotnet watch (useful when running Umbraco in the VS debugger)",
        };
        var outputOpt = new Option<string?>("--output", "-o")
        {
            Description = "Package root directory (defaults to current directory)",
        };
        var verboseOpt = new Option<bool>("--verbose", "-v")
        {
            Description = "Stream raw process output instead of the filtered event log",
        };
        var noGenerateOpt = new Option<bool>("--no-generate")
        {
            Description = "Do not regenerate the typed API client when the backend contract changes",
        };
        var openOpt = new Option<bool>("--open")
        {
            Description = "Open the backoffice in the browser once Umbraco is listening",
        };

        var command = new Command("dev", "Start dotnet watch + vite watch pointed at a live Umbraco instance");
        command.Arguments.Add(versionArg);
        command.Options.Add(frontendOnlyOpt);
        command.Options.Add(outputOpt);
        command.Options.Add(verboseOpt);
        command.Options.Add(noGenerateOpt);
        command.Options.Add(openOpt);

        command.SetAction(async (parseResult, ct) =>
        {
            var versionInput = parseResult.GetValue(versionArg);
            var frontendOnly = parseResult.GetValue(frontendOnlyOpt);
            var outputPath = parseResult.GetValue(outputOpt);
            var verbose = parseResult.GetValue(verboseOpt);
            var noGenerate = parseResult.GetValue(noGenerateOpt);
            var open = parseResult.GetValue(openOpt);

            AnsiConsole.Write(new FigletText("BellaBoot").Color(Color.HotPink));

            var targetDir = Workspace.ResolveTargetDir(outputPath);

            var extensionDir = Workspace.FindExtensionDir(targetDir);
            var backendCsproj = Workspace.FindBackendCsproj(targetDir);

            if (extensionDir is null && backendCsproj is null)
            {
                AnsiConsole.MarkupLine("[red]Error:[/] No [grey]*.Extension[/] or [grey]*.Backend[/] folder found. Run from your package root.");
                return 1;
            }
            if (extensionDir is null && frontendOnly)
            {
                AnsiConsole.MarkupLine("[red]Error:[/] [grey]--frontend-only[/] requires a [grey]*.Extension[/] folder — this looks like a backend-only package.");
                return 1;
            }

            var backendOnly = extensionDir is null;
            var packageName = backendCsproj is not null
                ? Workspace.ReadPackageId(backendCsproj)
                : Path.GetFileName(extensionDir!).Replace(".Extension", "");
            var namelower = packageName.ToLowerInvariant();

            var umbracoRoot = Path.Combine(targetDir, "Umbraco");
            if (!Directory.Exists(umbracoRoot))
            {
                AnsiConsole.MarkupLine("[red]Error:[/] No [grey]Umbraco/[/] folder found. Run [grey]bellaboot target[/] first.");
                return 1;
            }

            var selectedVersion = Workspace.ResolveInstance(umbracoRoot, versionInput);
            if (selectedVersion is null)
                return 1;

            var umbracoDir = Path.Combine(umbracoRoot, selectedVersion);
            var wwwrootPath = Path.Combine(umbracoDir, "wwwroot", "App_Plugins", $"{namelower}.frontend");

            var generateEnabled = !frontendOnly && !noGenerate
                && extensionDir is not null && Workspace.HasGenerateScript(extensionDir);
            var logsDir = Path.Combine(targetDir, ".bellaboot", "logs");

            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine($"  Umbraco    : [cyan]{selectedVersion}[/]");
            AnsiConsole.MarkupLine($"  Frontend   : [cyan]{(backendOnly ? "none (backend-only)" : $"{namelower}.frontend")}[/]");
            AnsiConsole.MarkupLine($"  Mode       : [cyan]{(backendOnly ? "dotnet watch" : frontendOnly ? "frontend only" : "dotnet watch + vite")}[/]");
            AnsiConsole.MarkupLine($"  API client : [cyan]{(generateEnabled ? "auto-regenerate on contract change" : "off")}[/]");
            AnsiConsole.MarkupLine($"  Raw logs   : [grey]{Path.GetRelativePath(targetDir, logsDir)}\\[/]");
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine($"[grey]Press Ctrl+C to stop.{(verbose ? "" : " Use --verbose for raw output.")}[/]");
            AnsiConsole.WriteLine();

            // Ensure npm dependencies are installed
            if (!backendOnly && !Directory.Exists(Path.Combine(extensionDir!, "node_modules")))
            {
                AnsiConsole.MarkupLine("[yellow]node_modules not found[/] — running npm install...");
                var (installFile, installArgs) = Workspace.NpmCommand(["install"]);
                var (installCode, installOutput) = await Workspace.RunAsync(installFile, installArgs, extensionDir!, ct);
                if (installCode != 0)
                {
                    AnsiConsole.MarkupLine("[red]npm install failed[/]");
                    AnsiConsole.MarkupLine($"[grey]{installOutput}[/]");
                    return 1;
                }
                AnsiConsole.MarkupLine("[green]npm install done[/]");
                AnsiConsole.WriteLine();
            }

            // ------------------------------------------------------------------
            // Auto-regeneration of the typed API client
            // ------------------------------------------------------------------

            string? baseUrl = null;
            var lastHash = Workspace.ReadSwaggerHash(targetDir);
            var generateGate = new SemaphoreSlim(1, 1);
            CancellationTokenSource? debounce = null;

            async Task CheckSwaggerAsync(CancellationToken checkCt)
            {
                if (baseUrl is null || !await generateGate.WaitAsync(0, CancellationToken.None))
                    return;
                try
                {
                    var swaggerUrl = Workspace.SwaggerUrl(baseUrl, packageName);
                    using var http = Workspace.CreateLocalhostClient(TimeSpan.FromSeconds(5));
                    var spec = await Workspace.FetchWithRetryAsync(http, swaggerUrl, attempts: 5, TimeSpan.FromSeconds(1.5), checkCt);
                    if (spec is null)
                        return;

                    var hash = Workspace.Sha256(spec);
                    if (hash == lastHash)
                        return;

                    WriteLine("[magenta][[api]][/] contract changed — regenerating typed client...");
                    var (code, _) = await Workspace.RunNpmGenerateAsync(extensionDir!, swaggerUrl, checkCt);
                    if (code == 0)
                    {
                        lastHash = hash;
                        Workspace.WriteSwaggerHash(targetDir, hash);
                        WriteLine("[magenta][[api]][/] [green]typed client regenerated → src/api/[/]");
                    }
                    else
                    {
                        WriteLine("[magenta][[api]][/] [red]openapi-ts failed[/] — run [grey]bellaboot generate[/] to see why");
                    }
                }
                catch (OperationCanceledException)
                {
                }
                finally
                {
                    generateGate.Release();
                }
            }

            void ScheduleSwaggerCheck()
            {
                if (!generateEnabled || baseUrl is null)
                    return;

                var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                Interlocked.Exchange(ref debounce, cts)?.Cancel();
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(2), cts.Token);
                        await CheckSwaggerAsync(cts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }, CancellationToken.None);
            }

            // ------------------------------------------------------------------
            // Output rendering
            // ------------------------------------------------------------------

            var dotnetErrorBlock = false;
            var browserOpened = false;

            void HandleDotnetLine(string raw, bool isStdErr)
            {
                if (verbose)
                {
                    WriteLine($"[blue][[dotnet]][/] {(isStdErr ? $"[red]{Markup.Escape(raw)}[/]" : Markup.Escape(raw))}");
                    return;
                }

                var line = raw.TrimEnd();
                if (line.Length == 0)
                    return;

                var listening = ListeningRegex.Match(line);
                if (listening.Success)
                {
                    dotnetErrorBlock = false;
                    var url = listening.Groups[1].Value;
                    WriteLine($"[blue][[dotnet]][/] [bold green]➜ {url}[/]");
                    if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        baseUrl = url;
                        if (open && !browserOpened)
                        {
                            browserOpened = true;
                            TryOpenBrowser($"{url.TrimEnd('/')}/umbraco");
                        }
                        ScheduleSwaggerCheck();
                    }
                    return;
                }

                if (line.StartsWith("dotnet watch", StringComparison.OrdinalIgnoreCase))
                {
                    dotnetErrorBlock = false;
                    var msg = line["dotnet watch".Length..].TrimStart(' ', ':', '⌚', '️').Trim();
                    if (msg.Length == 0
                        || msg.StartsWith("Started")
                        || msg.StartsWith("Building")
                        || msg.StartsWith("Hot reload capabilities")
                        || msg.Contains("Press \"Ctrl + R\"", StringComparison.OrdinalIgnoreCase))
                        return;

                    if (msg.Contains("Hot reload", StringComparison.OrdinalIgnoreCase)
                        && (msg.Contains("succeeded", StringComparison.OrdinalIgnoreCase) || msg.Contains("applied", StringComparison.OrdinalIgnoreCase)))
                    {
                        WriteLine($"[blue][[dotnet]][/] [grey]{Markup.Escape(msg)}[/]");
                        ScheduleSwaggerCheck();
                        return;
                    }

                    var color = msg.Contains("Exited", StringComparison.OrdinalIgnoreCase) ? "red" : "grey";
                    WriteLine($"[blue][[dotnet]][/] [{color}]{Markup.Escape(msg)}[/]");
                    return;
                }

                var serilog = SerilogRegex.Match(line);
                if (serilog.Success)
                {
                    var level = serilog.Groups[1].Value;
                    if (level is "ERR" or "FTL")
                    {
                        dotnetErrorBlock = true;
                        WriteLine($"[blue][[dotnet]][/] [red]{Markup.Escape(line)}[/]");
                    }
                    else if (level is "WRN")
                    {
                        dotnetErrorBlock = false;
                        WriteLine($"[blue][[dotnet]][/] [yellow]{Markup.Escape(line)}[/]");
                    }
                    else
                    {
                        dotnetErrorBlock = false;
                    }
                    return;
                }

                if (line.StartsWith("fail:") || line.StartsWith("crit:"))
                {
                    dotnetErrorBlock = true;
                    WriteLine($"[blue][[dotnet]][/] [red]{Markup.Escape(line)}[/]");
                    return;
                }
                if (line.StartsWith("warn:"))
                {
                    dotnetErrorBlock = false;
                    WriteLine($"[blue][[dotnet]][/] [yellow]{Markup.Escape(line)}[/]");
                    return;
                }
                if (line.StartsWith("info:") || line.StartsWith("dbug:") || line.StartsWith("trce:"))
                {
                    dotnetErrorBlock = false;
                    return;
                }

                if (ErrorLineRegex.IsMatch(line))
                {
                    dotnetErrorBlock = true;
                    WriteLine($"[blue][[dotnet]][/] [red]{Markup.Escape(line)}[/]");
                    return;
                }
                if (WarnLineRegex.IsMatch(line))
                {
                    WriteLine($"[blue][[dotnet]][/] [yellow]{Markup.Escape(line)}[/]");
                    return;
                }

                if (dotnetErrorBlock)
                    WriteLine($"[blue][[dotnet]][/] [red]{Markup.Escape(line)}[/]");
            }

            var viteErrorBlock = false;

            void HandleViteLine(string raw, bool isStdErr)
            {
                if (verbose)
                {
                    WriteLine($"[cyan][[vite]][/] {(isStdErr ? $"[red]{Markup.Escape(raw)}[/]" : Markup.Escape(raw))}");
                    return;
                }

                var line = raw.TrimEnd();
                if (line.Length == 0)
                    return;

                var built = ViteBuiltRegex.Match(line);
                if (built.Success)
                {
                    viteErrorBlock = false;
                    WriteLine($"[cyan][[vite]][/] [green]rebuilt in {built.Groups[1].Value}[/] [grey]→ App_Plugins/{namelower}.frontend[/]");
                    return;
                }

                if (line.Contains("watching for file changes", StringComparison.OrdinalIgnoreCase))
                {
                    viteErrorBlock = false;
                    WriteLine($"[cyan][[vite]][/] [grey]watching for file changes[/]");
                    return;
                }

                if (line.Contains("error", StringComparison.OrdinalIgnoreCase)
                    || line.Contains('✘')
                    || line.Contains("failed", StringComparison.OrdinalIgnoreCase))
                {
                    viteErrorBlock = true;
                    WriteLine($"[cyan][[vite]][/] [red]{Markup.Escape(line)}[/]");
                    return;
                }

                if (viteErrorBlock)
                    WriteLine($"[cyan][[vite]][/] [red]{Markup.Escape(line)}[/]");
            }

            // ------------------------------------------------------------------
            // Processes
            // ------------------------------------------------------------------

            var children = new List<(string Name, Process Process, ChildLog Log)>();

            if (!frontendOnly)
            {
                var dotnetEnv = new Dictionary<string, string> { ["BELLABOOT_DEV"] = "true" };
                if (!verbose)
                {
                    dotnetEnv["DOTNET_WATCH_SUPPRESS_EMOJIS"] = "1";
                    dotnetEnv["DOTNET_CLI_UI_LANGUAGE"] = "en";
                    dotnetEnv["Logging__LogLevel__Default"] = "Warning";
                    dotnetEnv["Serilog__MinimumLevel__Default"] = "Warning";
                    dotnetEnv["Serilog__MinimumLevel__Override__Microsoft.Hosting.Lifetime"] = "Information";
                }

                var log = new ChildLog(Path.Combine(logsDir, "dotnet.log"));
                var process = StartStreaming("dotnet", ["watch", "run"], umbracoDir, dotnetEnv, log, HandleDotnetLine);
                children.Add(("dotnet", process, log));
            }

            if (!backendOnly)
            {
                var (npmFile, npmArgs) = Workspace.NpmCommand(["run", "dev"]);
                var log = new ChildLog(Path.Combine(logsDir, "vite.log"));
                var process = StartStreaming(
                    npmFile, npmArgs, extensionDir!,
                    new Dictionary<string, string> { ["OUT_DIR"] = wwwrootPath },
                    log, HandleViteLine);
                children.Add(("vite", process, log));
            }

            ct.Register(() =>
            {
                foreach (var (_, p, _) in children.Where(c => !c.Process.HasExited))
                    p.Kill(entireProcessTree: true);
            });

            var waits = children.ToDictionary(c => c.Process.WaitForExitAsync(CancellationToken.None), c => c);
            var firstDone = await Task.WhenAny(waits.Keys);

            var exitCode = 0;
            if (!ct.IsCancellationRequested)
            {
                var (name, process, log) = waits[firstDone];
                exitCode = process.ExitCode == 0 ? 1 : process.ExitCode;
                WriteLine($"[red]{name} exited with code {process.ExitCode}[/] — stopping.");
                if (!verbose)
                {
                    foreach (var line in log.Tail(15))
                        WriteLine($"[grey]{Markup.Escape(line)}[/]");
                    WriteLine($"[grey]Full output: {Path.Combine(Path.GetRelativePath(targetDir, logsDir), $"{name}.log")}[/]");
                }

                foreach (var (_, p, _) in children.Where(c => !c.Process.HasExited))
                    p.Kill(entireProcessTree: true);
            }

            await Task.WhenAll(waits.Keys);
            foreach (var (_, _, log) in children)
                log.Dispose();

            return exitCode;
        });

        return command;
    }

    private static void WriteLine(string markup)
    {
        lock (ConsoleLock)
            AnsiConsole.MarkupLine(markup);
    }

    private static Process StartStreaming(
        string fileName, string[] args, string workingDir,
        Dictionary<string, string>? env, ChildLog log, Action<string, bool> onLine)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);
        if (env is not null)
            foreach (var (key, value) in env)
                psi.Environment[key] = value;

        var process = Process.Start(psi)!;

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            log.Add(e.Data);
            onLine(e.Data, false);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            log.Add(e.Data);
            onLine(e.Data, true);
        };

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    private static void TryOpenBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    private sealed class ChildLog : IDisposable
    {
        private readonly StreamWriter _writer;
        private readonly Queue<string> _tail = new();
        private readonly object _sync = new();

        public ChildLog(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            _writer = new StreamWriter(path, append: false) { AutoFlush = true };
        }

        public void Add(string line)
        {
            lock (_sync)
            {
                _writer.WriteLine(line);
                _tail.Enqueue(line);
                while (_tail.Count > 40)
                    _tail.Dequeue();
            }
        }

        public string[] Tail(int count)
        {
            lock (_sync)
                return _tail.TakeLast(count).ToArray();
        }

        public void Dispose()
        {
            lock (_sync)
                _writer.Dispose();
        }
    }
}
