using System.Text.Json;
using Spectre.Console;

namespace Umbraco.Community.BellaBoot;

internal sealed record UmbracoMajor(int Major, string Channel, string Latest, IReadOnlyList<string> Versions)
{
    public bool IsLts => Channel.Equals("LTS", StringComparison.OrdinalIgnoreCase);
}

// Selection is what the user asked for (Latest, LTS, 18, 17.8, 17.8.2…); Version is the exact
// release it resolved to, or null when neither releases.umbraco.com nor NuGet could be reached.
internal sealed record VersionChoice(string Selection, string? Version);

internal static class UmbracoReleases
{
    public static readonly Version Minimum = new(17, 5, 0);
    public const int NewestVerifiedMajor = 19;

    private const string ReleasesApi = "https://releases.umbraco.com/api/releases/all";
    private const string NuGetIndex = "https://api.nuget.org/v3-flatcontainer/umbraco.cms/index.json";

    public static async Task<VersionChoice?> ChooseAsync(string? input, CancellationToken ct)
    {
        var majors = await AnsiConsole.Status()
            .StartAsync("Checking Umbraco releases...", async ctx =>
            {
                ctx.Spinner(Spinner.Known.Dots);
                return await FetchSupportedMajorsAsync(ct);
            });

        if (string.IsNullOrWhiteSpace(input))
            input = Prompt(majors);

        return await ResolveAsync(input.Trim(), majors, ct);
    }

    private static string Prompt(List<UmbracoMajor> majors)
    {
        const string other = "Another version...";

        if (majors.Count == 0)
        {
            AnsiConsole.MarkupLine("[yellow]Warning:[/] Could not reach releases.umbraco.com or NuGet — enter a version or pick a release stream.");
            var fallback = AnsiConsole.Prompt(new SelectionPrompt<string>()
                .Title("Which [bold]Umbraco version[/] do you want to target?")
                .AddChoices("Latest", "LTS", other));
            return fallback == other ? AskVersion() : fallback;
        }

        var newest = majors[0].Major;
        var labels = majors.ToDictionary(
            m => $"{m.Latest,-9} {(m.IsLts ? "LTS" : "STS")}{(m.Major == newest ? " · latest" : "")}{(m.Major > NewestVerifiedMajor ? " · not yet verified by BellaBoot" : "")}",
            m => m.Latest);

        var choice = AnsiConsole.Prompt(new SelectionPrompt<string>()
            .Title("Which [bold]Umbraco version[/] do you want to target?")
            .AddChoices([.. labels.Keys, other]));

        return choice == other ? AskVersion() : labels[choice];
    }

    private static string AskVersion() =>
        AnsiConsole.Ask<string>($"Version [grey](a major like 18, a minor like 17.8, or exact like 17.8.2 — {Minimum} or newer)[/]:");

    private static async Task<VersionChoice?> ResolveAsync(string input, List<UmbracoMajor> majors, CancellationToken ct)
    {
        string? resolved;

        if (input.Equals("Latest", StringComparison.OrdinalIgnoreCase))
        {
            resolved = majors.FirstOrDefault()?.Latest;
            return Accept("Latest", resolved);
        }

        if (input.Equals("LTS", StringComparison.OrdinalIgnoreCase))
        {
            resolved = majors.FirstOrDefault(m => m.IsLts)?.Latest;
            return Accept("LTS", resolved);
        }

        var parts = input.Split('-', 2)[0].Split('.');
        if (parts.Length is < 1 or > 3 || parts.Any(p => !int.TryParse(p, out _)))
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] [grey]{Markup.Escape(input)}[/] is not a version. Use Latest, LTS, a major (18), a minor (17.8) or an exact version (17.8.2).");
            return null;
        }

        var major = int.Parse(parts[0]);
        var line = majors.FirstOrDefault(m => m.Major == major);

        if (parts.Length < 3)
        {
            var prefix = $"{input}.";
            resolved = parts.Length == 1
                ? line?.Latest
                : line?.Versions.FirstOrDefault(v => v.StartsWith(prefix, StringComparison.Ordinal));

            if (resolved is null)
            {
                AnsiConsole.MarkupLine(majors.Count == 0
                    ? $"[red]Error:[/] Could not resolve [grey]{input}[/] without releases.umbraco.com — pass an exact version instead."
                    : $"[red]Error:[/] No supported Umbraco release matches [grey]{input}[/] ({Minimum} or newer).");
                return null;
            }

            return Accept(input, resolved);
        }

        if (!IsSupported(input))
            return Accept(input, input);

        // Exact versions: the releases API only lists stable versions, so anything it doesn't know
        // (prereleases, brand-new patches) is checked against NuGet before we try to install it
        var known = line?.Versions.Contains(input) == true
            || await ExistsOnNuGetAsync(input, ct) != false;
        if (!known)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] Umbraco.Cms [grey]{input}[/] does not exist on NuGet.");
            return null;
        }

        return Accept(input, input);
    }

    private static VersionChoice? Accept(string selection, string? version)
    {
        if (version is null)
            return new VersionChoice(selection, null);

        if (!IsSupported(version))
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] BellaBoot supports Umbraco [cyan]{Minimum}[/] and newer — [grey]{version}[/] is too old.");
            return null;
        }

        if (MajorOf(version) > NewestVerifiedMajor)
            AnsiConsole.MarkupLine($"[yellow]Note:[/] Umbraco {MajorOf(version)} is newer than BellaBoot has been verified against ({NewestVerifiedMajor}) — expect rough edges.");

        return new VersionChoice(selection, version);
    }

    public static bool IsSupported(string version) =>
        System.Version.TryParse(version.Split('-', 2)[0], out var parsed) && parsed >= Minimum;

    public static int? MajorOf(string? version) =>
        version is not null && int.TryParse(version.Split('.', 2)[0], out var major) ? major : null;

    // Supported majors (newest first) from releases.umbraco.com; NuGet when that is unreachable
    public static async Task<List<UmbracoMajor>> FetchSupportedMajorsAsync(CancellationToken ct)
    {
        var majors = await FetchFromReleasesApiAsync(ct) ?? await FetchFromNuGetAsync(ct) ?? [];
        return majors
            .Select(m => m with { Versions = m.Versions.Where(IsSupported).ToList() })
            .Where(m => m.Versions.Count > 0 && IsSupported(m.Latest))
            .OrderByDescending(m => m.Major)
            .ToList();
    }

    private static async Task<List<UmbracoMajor>?> FetchFromReleasesApiAsync(CancellationToken ct)
    {
        try
        {
            using var http = CreateClient();
            using var doc = JsonDocument.Parse(await http.GetStringAsync(ReleasesApi, ct));

            return doc.RootElement.GetProperty("versions").EnumerateArray()
                .Select(v => new UmbracoMajor(
                    v.GetProperty("major").GetInt32(),
                    v.GetProperty("channel").GetString() ?? "STS",
                    v.GetProperty("latest_version").GetString()!,
                    v.GetProperty("releases").EnumerateArray()
                        .Select(r => r.GetProperty("version").GetString()!)
                        .ToList()))
                .ToList();
        }
        catch
        {
            return null;
        }
    }

    private static async Task<List<UmbracoMajor>?> FetchFromNuGetAsync(CancellationToken ct)
    {
        try
        {
            using var http = CreateClient();
            using var doc = JsonDocument.Parse(await http.GetStringAsync(NuGetIndex, ct));

            return doc.RootElement.GetProperty("versions").EnumerateArray()
                .Select(v => v.GetString()!)
                .Where(v => !v.Contains('-'))
                .GroupBy(v => MajorOf(v)!.Value)
                .Select(g =>
                {
                    var versions = g.OrderByDescending(v => System.Version.Parse(v)).ToList();
                    // Umbraco's LTS majors come every four releases (13, 17, 21…)
                    var channel = g.Key >= 13 && (g.Key - 13) % 4 == 0 ? "LTS" : "STS";
                    return new UmbracoMajor(g.Key, channel, versions[0], versions);
                })
                .ToList();
        }
        catch
        {
            return null;
        }
    }

    // null = NuGet unreachable (don't block on it)
    private static async Task<bool?> ExistsOnNuGetAsync(string version, CancellationToken ct)
    {
        try
        {
            using var http = CreateClient();
            using var doc = JsonDocument.Parse(await http.GetStringAsync(NuGetIndex, ct));
            return doc.RootElement.GetProperty("versions").EnumerateArray()
                .Any(v => string.Equals(v.GetString(), version, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return null;
        }
    }

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("BellaBoot/1.2");
        return http;
    }
}
