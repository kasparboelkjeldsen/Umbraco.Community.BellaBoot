using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Umbraco.Community.BellaBoot.Drive.Core;

/// <summary>
/// Runs Umbraco's official MCP package (@umbraco-cms/mcp-dev, MIT) through its one-shot CLI flags.
/// The package is installed from npm into ~/.bellaboot/mcp/&lt;version&gt;, never redistributed.
/// </summary>
public static partial class McpPackage
{
    public const string PackageName = "@umbraco-cms/mcp-dev";
    private static readonly TimeSpan RefreshAfter = TimeSpan.FromDays(7);

    /// <summary>npm versions track the CMS, so the site's major is the version to install.</summary>
    public static async Task<string> ResolveVersionAsync(UmbracoClient client, string? requested, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(requested))
            return VersionRegex().IsMatch(requested.Trim())
                ? requested.Trim()
                : throw new CliException(ExitCodes.Usage, $"Invalid --mcp-version '{requested}'. Use a major (19) or an exact version (19.0.0).");

        var info = await client.GetAsync("server/information", null, ct);
        var version = info?["version"]?.GetValue<string>();
        var major = version?.Split('.')[0];
        return int.TryParse(major, out _)
            ? major!
            : throw new CliException(ExitCodes.ApiError, "Could not read the site's Umbraco version. Pass --mcp-version <major>.");
    }

    public static async Task<string> EnsureInstalledAsync(string version, bool refresh, CancellationToken ct)
    {
        var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".bellaboot", "mcp");
        var target = Path.Combine(home, version);
        var entry = Path.Combine(target, "node_modules", "@umbraco-cms", "mcp-dev", "dist", "index.js");
        var installed = File.Exists(entry);
        if (installed && !refresh && DateTime.UtcNow - Directory.GetCreationTimeUtc(target) < RefreshAfter)
            return entry;

        Output.Info($"{(installed ? "Refreshing" : "Installing")} {PackageName}@{version}...");
        var staging = Path.Combine(home, $".{version}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(staging, "package.json"), "{\"private\":true}", ct);
            var (file, args) = Workspace.NpmCommand(["install", "--no-audit", "--no-fund", "--omit=dev", $"{PackageName}@{version}"]);
            var (code, output) = await RunOrExplainAsync(async () => await Workspace.RunAsync(file, args, staging, ct));
            if (code != 0)
            {
                if (installed && !refresh)
                {
                    Output.Info($"Refresh failed, using the installed copy: {LastLine(output)}");
                    return entry;
                }
                throw new CliException(ExitCodes.ApiError, $"npm install {PackageName}@{version} failed.", JsonValue.Create(output.Trim()));
            }

            try
            {
                if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
                Directory.Move(staging, target);
                Directory.SetCreationTimeUtc(target, DateTime.UtcNow);
            }
            catch (Exception e) when ((e is IOException or UnauthorizedAccessException) && File.Exists(entry))
            {
                Output.Info("Another process is using the installed copy; keeping it.");
            }
            return entry;
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public static async Task<string> RunAsync(string entry, ConnectionSettings settings, string[] flags, CancellationToken ct)
    {
        var env = new Dictionary<string, string>
        {
            ["UMBRACO_BASE_URL"] = settings.BaseUrl,
            ["UMBRACO_CLIENT_ID"] = settings.ClientId,
            ["UMBRACO_CLIENT_SECRET"] = settings.ClientSecret,
            ["NODE_NO_WARNINGS"] = "1",
        };
        if (settings.Insecure) env["NODE_TLS_REJECT_UNAUTHORIZED"] = "0";

        // The package loads ./.env by default. The working directory may be a cloned repo, so it gets an empty file instead.
        var noEnv = Path.Combine(Path.GetDirectoryName(entry)!, "bellaboot-empty.env");
        if (!File.Exists(noEnv) || new FileInfo(noEnv).Length > 0) await File.WriteAllTextAsync(noEnv, "", ct);

        var (code, stdout, stderr) = await RunOrExplainAsync(async () =>
            await Workspace.RunSplitAsync("node", [entry, "--env", noEnv, .. flags], Directory.GetCurrentDirectory(), ct, env));
        return Interpret(code, stdout, stderr);
    }

    /// <summary>
    /// Returns stdout, or throws. Exit codes 0/1 are trusted. Some Node versions on Windows abort while exiting,
    /// after the output is complete (libuv UV_HANDLE_CLOSING); only then is the outcome read from the output.
    /// </summary>
    internal static string Interpret(int exitCode, string stdout, string stderr)
    {
        var lines = stderr.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0).ToList();
        var abortedOnExit = exitCode is not (0 or 1) && lines.Any(l => l.Contains("UV_HANDLE_CLOSING"));
        lines.RemoveAll(l => l.Contains("UV_HANDLE_CLOSING"));

        var error = lines.FirstOrDefault(l => ErrorRegex().IsMatch(l));
        var problem = ProblemStatus(stdout);
        var failed = abortedOnExit ? error is not null || problem is not null : exitCode != 0;
        if (!failed)
        {
            foreach (var line in lines) Output.Info(line);
            return stdout;
        }

        var message = error ?? (lines.Count > 0 ? string.Join(" ", lines) : $"{PackageName} exited with code {exitCode}.");
        var details = stdout.Trim().Length > 0 ? ParseOutput(stdout) : null;
        var status = HttpStatusRegex().Match(string.Join("\n", lines)) is { Success: true } m ? int.Parse(m.Groups[1].Value) : problem;
        if (status is not null) throw new ApiException(status.Value, message, details);
        if (message.Contains("--list-tools"))
            throw new CliException(ExitCodes.NotFound, message.Replace("--list-tools", "bellaboot drive tool list"), details);
        throw new CliException(message.StartsWith("Input validation error") ? ExitCodes.Usage : ExitCodes.ApiError, message, details);
    }

    internal static JsonNode ParseOutput(string stdout)
    {
        var text = stdout.Trim();
        if (text.Length == 0) return new JsonObject { ["ok"] = true };
        try { return JsonNode.Parse(text) ?? new JsonObject { ["ok"] = true }; }
        catch (JsonException) { return new JsonObject { ["text"] = text }; }
    }

    /// <summary>Column positions come from the separator row, so cell text may contain " | ".</summary>
    internal static JsonArray ParseToolTable(string table)
    {
        var lines = table.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var separator = lines.FindIndex(l => l.StartsWith("---") && l.Contains("-+-"));
        var result = new JsonArray();
        if (separator < 0) return result;

        var widths = lines[separator].Split("-+-").Select(c => c.Length).ToArray();
        foreach (var line in lines.Skip(separator + 1).Where(l => l.Trim().Length > 0))
        {
            var cells = new string[widths.Length];
            for (int i = 0, at = 0; i < widths.Length; at += widths[i] + 3, i++)
                cells[i] = at >= line.Length ? "" : line.Substring(at, Math.Min(widths[i], line.Length - at)).Trim();
            if (cells.Length < 6 || cells[0].Length == 0) continue;
            result.Add(new JsonObject
            {
                ["name"] = cells[0],
                ["collection"] = cells[1],
                ["slices"] = new JsonArray(cells[2].Split(',').Select(s => (JsonNode)JsonValue.Create(s)!).ToArray()),
                ["readOnly"] = cells[3] == "Y",
                ["destructive"] = cells[4] == "Y",
                ["description"] = cells[5],
            });
        }
        return result;
    }

    private static int? ProblemStatus(string stdout)
    {
        try
        {
            return JsonNode.Parse(stdout) is JsonObject o && o.ContainsKey("title") && o["status"] is JsonValue v
                && v.TryGetValue<int>(out var status) && status >= 400 ? status : null;
        }
        catch (JsonException) { return null; }
    }

    private static async Task<T> RunOrExplainAsync<T>(Func<Task<T>> run)
    {
        try { return await run(); }
        catch (Win32Exception)
        {
            throw new CliException(ExitCodes.Usage, "Node.js was not found. `drive tool` runs Umbraco's MCP package and needs Node 22, 24 or 26+; the other drive commands do not.");
        }
    }

    private static string LastLine(string text) => text.Trim().Split('\n')[^1].Trim();

    [GeneratedRegex(@"^\d+(\.\d+){0,2}(-[0-9A-Za-z.]+)?$")]
    private static partial Regex VersionRegex();

    [GeneratedRegex(@"^(Error in tool |Tool '.*' (failed|not found)|Input validation error|Invalid JSON|Could not |Cannot )")]
    private static partial Regex ErrorRegex();

    [GeneratedRegex(@"\(HTTP (\d{3})\)")]
    private static partial Regex HttpStatusRegex();
}
