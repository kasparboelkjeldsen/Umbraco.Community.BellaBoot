using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Spectre.Console;

namespace Umbraco.Community.BellaBoot;

internal static class Workspace
{
    public static string ResolveTargetDir(string? outputPath) =>
        string.IsNullOrEmpty(outputPath)
            ? Directory.GetCurrentDirectory()
            : Path.GetFullPath(outputPath);

    public static string? FindExtensionDir(string targetDir) =>
        Directory.GetDirectories(targetDir, "*.Extension").FirstOrDefault();

    public static string? FindBackendCsproj(string targetDir) =>
        Directory.GetDirectories(targetDir, "*.Backend")
            .SelectMany(d => Directory.GetFiles(d, "*.csproj"))
            .FirstOrDefault();

    public static string ReadPackageId(string csprojPath)
    {
        try
        {
            var doc = XDocument.Load(csprojPath);
            return doc.Descendants("PackageId").FirstOrDefault()?.Value
                ?? Path.GetFileNameWithoutExtension(csprojPath);
        }
        catch
        {
            return Path.GetFileNameWithoutExtension(csprojPath);
        }
    }

    public static List<string> ListInstances(string umbracoRoot) =>
        Directory.Exists(umbracoRoot)
            ? Directory.GetDirectories(umbracoRoot)
                .Select(d => Path.GetFileName(d)!)
                .OrderByDescending(n => n)
                .ToList()
            : [];

    public static string? ResolveInstance(string umbracoRoot, string? versionInput)
    {
        var instances = ListInstances(umbracoRoot);

        if (instances.Count == 0)
        {
            AnsiConsole.MarkupLine("[yellow]No Umbraco instances found.[/] Run [grey]bellaboot target[/] first.");
            return null;
        }

        if (!string.IsNullOrEmpty(versionInput))
        {
            if (!instances.Contains(versionInput))
            {
                AnsiConsole.MarkupLine($"[red]Error:[/] [grey]Umbraco/{versionInput}[/] does not exist.");
                AnsiConsole.MarkupLine($"Available: {string.Join(", ", instances.Select(i => $"[grey]{i}[/]"))}");
                return null;
            }
            return versionInput;
        }

        if (instances.Count == 1)
        {
            AnsiConsole.MarkupLine($"Auto-selected [cyan]{instances[0]}[/]");
            return instances[0];
        }

        return AnsiConsole.Prompt(
            new SelectionPrompt<string>()
                .Title("Which [bold]Umbraco instance[/] do you want to target?")
                .AddChoices(instances));
    }

    public static string? GetInstanceHttpsUrl(string instanceDir)
    {
        var launchSettings = Path.Combine(instanceDir, "Properties", "launchSettings.json");
        if (!File.Exists(launchSettings))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(launchSettings));
            if (!doc.RootElement.TryGetProperty("profiles", out var profiles))
                return null;

            var urls = new List<string>();
            foreach (var profile in profiles.EnumerateObject())
                if (profile.Value.TryGetProperty("applicationUrl", out var appUrl) && appUrl.GetString() is { } value)
                    urls.AddRange(value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

            return urls.FirstOrDefault(u => u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                ?? urls.FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    // Umbraco 19 serves package documents via Microsoft.AspNetCore.OpenApi at /umbraco/openapi/<doc>.json;
    // 17.5–18 serve them through Swashbuckle at /umbraco/swagger/<doc>/swagger.json
    public static string[] SwaggerUrlCandidates(string baseUrl, string packageName)
    {
        var root = baseUrl.TrimEnd('/');
        return
        [
            $"{root}/umbraco/openapi/{packageName}-api-v1.json",
            $"{root}/umbraco/swagger/{packageName}-api-v1/swagger.json",
        ];
    }

    // The first candidate that answers 200 wins; null when the instance isn't reachable or has no such document
    public static async Task<(string url, string spec)?> FetchSwaggerAsync(
        HttpClient http, string baseUrl, string packageName, int attempts, TimeSpan delay, CancellationToken ct)
    {
        for (var i = 0; i < attempts; i++)
        {
            foreach (var url in SwaggerUrlCandidates(baseUrl, packageName))
            {
                try
                {
                    using var response = await http.GetAsync(url, ct);
                    if (response.IsSuccessStatusCode)
                        return (url, await response.Content.ReadAsStringAsync(ct));
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return null;
                }
                catch
                {
                }
            }

            if (i < attempts - 1)
            {
                try { await Task.Delay(delay, ct); }
                catch (OperationCanceledException) { return null; }
            }
        }
        return null;
    }

    // Local dev instances use self-signed certificates
    public static HttpClient CreateLocalhostClient(TimeSpan timeout) =>
        new(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
        })
        { Timeout = timeout };

    public static bool IsPrerelease(string version) =>
        version.Contains('-');

    // The csproj/props may hold a floating version like "17.*" (the LTS template does this via CPM);
    // the restore that dotnet new already ran recorded the exact version it resolved to
    public static string? DetectRestoredUmbracoVersion(string projectDir)
    {
        var assetsPath = Path.Combine(projectDir, "obj", "project.assets.json");
        if (!File.Exists(assetsPath))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(assetsPath));
            if (!doc.RootElement.TryGetProperty("libraries", out var libraries))
                return null;

            foreach (var library in libraries.EnumerateObject())
                if (library.Name.StartsWith("Umbraco.Cms/", StringComparison.OrdinalIgnoreCase))
                    return library.Name["Umbraco.Cms/".Length..];

            return null;
        }
        catch
        {
            return null;
        }
    }

    // Last resort when only a floating/range version string is available: make it folder-safe ("17.*" → "17.x")
    public static string? SafeVersionFolder(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return null;

        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = string.Concat(version.Trim().Select(c => invalid.Contains(c) ? 'x' : c));
        return cleaned.Length == 0 ? null : cleaned;
    }

    // A prerelease Umbraco may require a .NET version the scaffolded backend doesn't
    // target yet — the nuspec's dependency groups tell us which framework it needs
    public static async Task<string?> FetchUmbracoTfmAsync(string version, CancellationToken ct)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("BellaBoot/1.0");
            var url = $"https://api.nuget.org/v3-flatcontainer/umbraco.cms/{version.ToLowerInvariant()}/umbraco.cms.nuspec";
            var xml = await http.GetStringAsync(url, ct);

            return XDocument.Parse(xml).Descendants()
                .Where(e => e.Name.LocalName == "group")
                .Select(g => NormalizeTfm(g.Attribute("targetFramework")?.Value))
                .Where(t => t is not null)
                .Distinct()
                .OrderByDescending(t => Version.Parse(t!["net".Length..]))
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private static string? NormalizeTfm(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        value = value.Trim();
        if (value.StartsWith("net", StringComparison.OrdinalIgnoreCase) && value.Length > 3 && char.IsDigit(value[3]))
            return value.ToLowerInvariant();

        var match = Regex.Match(value, @"Version=v([\d.]+)");
        return match.Success ? $"net{match.Groups[1].Value}" : null;
    }

    // Adds the framework + a matching Umbraco.Cms reference to the backend csproj if missing
    public static bool AddFrameworkToBackend(string backendCsproj, string tfm, string umbracoVersion)
    {
        var doc = XDocument.Load(backendCsproj);
        var changed = false;

        var tfmsEl = doc.Descendants("TargetFrameworks").FirstOrDefault();
        if (tfmsEl is null)
        {
            var singleEl = doc.Descendants("TargetFramework").FirstOrDefault();
            if (singleEl is null)
                return false;
            tfmsEl = new XElement("TargetFrameworks", singleEl.Value);
            singleEl.ReplaceWith(tfmsEl);
            changed = true;
        }

        var tfms = tfmsEl.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (!tfms.Contains(tfm))
        {
            tfms.Add(tfm);
            tfmsEl.Value = string.Join(';', tfms);
            changed = true;
        }

        var hasGroup = doc.Descendants("ItemGroup")
            .Any(g => (g.Attribute("Condition")?.Value ?? "").Contains($"'{tfm}'"));
        if (!hasGroup)
        {
            // A stable target opens the whole major; a prerelease pins its own floor
            var major = int.Parse(umbracoVersion.Split('.')[0]);
            var floor = IsPrerelease(umbracoVersion) ? umbracoVersion : $"{major}.0.0";
            doc.Root!.Add(new XElement("ItemGroup",
                new XAttribute("Condition", $"'$(TargetFramework)' == '{tfm}'"),
                new XElement("PackageReference",
                    new XAttribute("Include", "Umbraco.Cms"),
                    new XAttribute("Version", $"[{floor},{major + 1}.0.0)"))));
            changed = true;
        }

        if (changed)
        {
            var xmlSettings = new XmlWriterSettings { OmitXmlDeclaration = true, Indent = true };
            using var writer = XmlWriter.Create(backendCsproj, xmlSettings);
            doc.Save(writer);
        }

        return changed;
    }

    // Make sure the backend builds for the framework the target Umbraco needs — prereleases of a new
    // major, and packages scaffolded before that major existed (net10-only scaffolds targeting 19 → net11.0)
    public static async Task EnsureBackendFrameworkAsync(string? backendCsproj, string umbracoVersion, CancellationToken ct)
    {
        if (backendCsproj is null)
            return;

        var tfm = await AnsiConsole.Status()
            .StartAsync($"Checking .NET requirement for Umbraco {umbracoVersion}...", async ctx =>
            {
                ctx.Spinner(Spinner.Known.Dots);
                return await FetchUmbracoTfmAsync(umbracoVersion, ct);
            });

        if (tfm is null)
        {
            AnsiConsole.MarkupLine($"[yellow]Warning:[/] Could not determine the .NET version for [grey]Umbraco.Cms {umbracoVersion}[/] — add the TargetFramework to the backend manually if restore fails.");
            return;
        }

        if (AddFrameworkToBackend(backendCsproj, tfm, umbracoVersion))
            AnsiConsole.MarkupLine($"Added [cyan]{tfm}[/] to the backend for Umbraco [cyan]{umbracoVersion}[/]");
    }

    // uSync majors track Umbraco majors — the latest package on NuGet may be for a
    // newer Umbraco than the instance, so resolve the newest version of the matching major
    public static async Task<string?> FetchMatchingUsyncVersionAsync(string umbracoVersion, CancellationToken ct)
    {
        var major = Regex.Match(umbracoVersion, @"^\d+");
        if (!major.Success)
            return null;

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("BellaBoot/1.0");
            var json = await http.GetStringAsync("https://api.nuget.org/v3-flatcontainer/usync/index.json", ct);

            // The flat container lists versions in ascending semver order
            using var doc = JsonDocument.Parse(json);
            var matching = doc.RootElement.GetProperty("versions").EnumerateArray()
                .Select(v => v.GetString())
                .Where(v => v is not null && v.StartsWith($"{major.Value}.", StringComparison.Ordinal))
                .ToList();

            return matching.LastOrDefault(v => !v!.Contains('-')) ?? matching.LastOrDefault();
        }
        catch
        {
            return null;
        }
    }

    public static async Task InstallUsyncAsync(string projectDir, string umbracoVersion, CancellationToken ct)
    {
        var (code, output) = await AnsiConsole.Status()
            .StartAsync("Installing uSync...", async ctx =>
            {
                ctx.Spinner(Spinner.Known.Dots);
                var usyncVersion = await FetchMatchingUsyncVersionAsync(umbracoVersion, ct);
                if (usyncVersion is not null)
                    ctx.Status($"Installing uSync {usyncVersion}...");

                string[] args = usyncVersion is null
                    ? ["add", "package", "uSync"]
                    : ["add", "package", "uSync", "--version", usyncVersion];
                return await RunAsync("dotnet", args, projectDir, ct);
            });

        if (code != 0)
        {
            AnsiConsole.MarkupLine("[yellow]Warning:[/] uSync install failed — add manually with [grey]dotnet add package uSync[/]");
            AnsiConsole.MarkupLine($"[grey]{output}[/]");
        }
    }

    public static (string fileName, string[] args) NpmCommand(string[] npmArgs) =>
        OperatingSystem.IsWindows()
            ? ("cmd.exe", ["/c", "npm", .. npmArgs])
            : ("npm", npmArgs);

    public static bool HasGenerateScript(string extensionDir)
    {
        var packageJson = Path.Combine(extensionDir, "package.json");
        if (!File.Exists(packageJson))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(packageJson));
            return doc.RootElement.TryGetProperty("scripts", out var scripts)
                && scripts.TryGetProperty("generate", out _);
        }
        catch
        {
            return false;
        }
    }

    public static Task<(int exitCode, string output)> RunNpmGenerateAsync(
        string extensionDir, string swaggerUrl, CancellationToken ct)
    {
        var (file, args) = NpmCommand(["run", "generate"]);
        return RunAsync(file, args, extensionDir, ct, new Dictionary<string, string>
        {
            ["SWAGGER_URL"] = swaggerUrl,
            ["NODE_TLS_REJECT_UNAUTHORIZED"] = "0",
        });
    }

    public static async Task<(int exitCode, string output)> RunAsync(
        string fileName, string[] args, string workingDir,
        CancellationToken ct = default, Dictionary<string, string>? env = null)
    {
        var (exitCode, stdout, stderr) = await RunSplitAsync(fileName, args, workingDir, ct, env);
        return (exitCode, stdout + stderr);
    }

    // stdin is closed immediately so a child that would wait on it (e.g. an MCP server) cannot hang.
    public static async Task<(int exitCode, string stdout, string stderr)> RunSplitAsync(
        string fileName, string[] args, string workingDir,
        CancellationToken ct = default, Dictionary<string, string>? env = null)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDir,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new System.Text.UTF8Encoding(false),
            StandardErrorEncoding = new System.Text.UTF8Encoding(false),
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);
        if (env is not null)
            foreach (var (key, value) in env)
                psi.Environment[key] = value;

        using var process = Process.Start(psi)!;
        process.StandardInput.Close();
        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        return (process.ExitCode, await stdoutTask, await stderrTask);
    }
}
