using System.Diagnostics;
using System.Security.Cryptography;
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

    public static string SwaggerUrl(string baseUrl, string packageName) =>
        $"{baseUrl.TrimEnd('/')}/umbraco/swagger/{packageName}-api-v1/swagger.json";

    // Local dev instances use self-signed certificates
    public static HttpClient CreateLocalhostClient(TimeSpan timeout) =>
        new(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
        })
        { Timeout = timeout };

    public static async Task<string?> FetchWithRetryAsync(
        HttpClient http, string url, int attempts, TimeSpan delay, CancellationToken ct)
    {
        for (var i = 0; i < attempts; i++)
        {
            if (ct.IsCancellationRequested)
                return null;
            try
            {
                return await http.GetStringAsync(url, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return null;
            }
            catch
            {
                if (i < attempts - 1)
                {
                    try { await Task.Delay(delay, ct); }
                    catch (OperationCanceledException) { return null; }
                }
            }
        }
        return null;
    }

    public static string Sha256(string content) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content)));

    // Last generated swagger hash, persisted so dev sessions only regenerate on real contract changes
    public static string? ReadSwaggerHash(string targetDir)
    {
        var path = SwaggerHashPath(targetDir);
        return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
    }

    public static void WriteSwaggerHash(string targetDir, string hash)
    {
        var path = SwaggerHashPath(targetDir);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, hash);
    }

    private static string SwaggerHashPath(string targetDir) =>
        Path.Combine(targetDir, ".bellaboot", "swagger.hash");

    public static bool IsPrerelease(string version) =>
        version.Contains('-');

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
            var major = int.Parse(umbracoVersion.Split('.')[0]);
            doc.Root!.Add(new XElement("ItemGroup",
                new XAttribute("Condition", $"'$(TargetFramework)' == '{tfm}'"),
                new XElement("PackageReference",
                    new XAttribute("Include", "Umbraco.Cms"),
                    new XAttribute("Version", $"[{umbracoVersion},{major + 1}.0.0)"))));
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

    // For prerelease Umbraco targets: make sure the backend targets the framework that release needs
    public static async Task EnsureBackendFrameworkAsync(string? backendCsproj, string umbracoVersion, CancellationToken ct)
    {
        if (backendCsproj is null || !IsPrerelease(umbracoVersion))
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

        using var process = Process.Start(psi)!;
        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        return (process.ExitCode, stdout + stderr);
    }
}
