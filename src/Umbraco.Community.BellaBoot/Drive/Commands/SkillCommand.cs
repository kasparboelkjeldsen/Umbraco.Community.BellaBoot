using System.CommandLine;
using System.Reflection;
using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Drive.Commands;

public static class SkillCommand
{
    private const string StartMarker = "<!-- bellaboot-drive:start -->";
    private const string EndMarker = "<!-- bellaboot-drive:end -->";

    public static Command Build()
    {
        var command = new Command("skill", "Manage the bellaboot drive agent skill");
        command.Subcommands.Add(BuildInstall());
        return command;
    }

    private static Command BuildInstall()
    {
        var target = new Option<string>("--target") { Description = "Project directory to install into", DefaultValueFactory = _ => "." };
        var format = new Option<string>("--format") { Description = "claude | agents | both", DefaultValueFactory = _ => "claude" };
        var force = new Option<bool>("--force") { Description = "Overwrite an existing SKILL.md" };

        var install = new Command("install", "Install the bellaboot drive skill (Claude skill and/or AGENTS.md section)");
        install.Options.Add(target);
        install.Options.Add(format);
        install.Options.Add(force);

        install.SetRunner((parseResult, _) =>
        {
            var dir = Path.GetFullPath(parseResult.GetValue(target) ?? ".");
            var fmt = (parseResult.GetValue(format) ?? "claude").ToLowerInvariant();
            if (fmt is not ("claude" or "agents" or "both"))
                throw new CliException(ExitCodes.Usage, "--format must be claude, agents or both");

            var overwrite = parseResult.GetValue(force);
            var written = new List<string>();
            var skipped = new List<string>();
            var skill = LoadSkill();

            if (fmt is "claude" or "both")
            {
                var path = Path.Combine(dir, ".claude", "skills", "bellaboot-drive", "SKILL.md");
                if (File.Exists(path) && !overwrite)
                    skipped.Add(path);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllText(path, skill, new System.Text.UTF8Encoding(false));
                    written.Add(path);
                }
            }

            if (fmt is "agents" or "both")
            {
                var path = Path.Combine(dir, "AGENTS.md");
                Directory.CreateDirectory(dir);
                var section = $"{StartMarker}\n{StripFrontmatter(skill).Trim()}\n{EndMarker}\n";
                var existing = File.Exists(path) ? File.ReadAllText(path) : "";
                var start = existing.IndexOf(StartMarker, StringComparison.Ordinal);
                var end = existing.IndexOf(EndMarker, StringComparison.Ordinal);
                string updated;
                if (start >= 0 && end > start)
                    updated = existing[..start] + section.TrimEnd('\n') + existing[(end + EndMarker.Length)..];
                else if (existing.Length == 0)
                    updated = section;
                else
                    updated = existing.TrimEnd() + "\n\n" + section;
                File.WriteAllText(path, updated, new System.Text.UTF8Encoding(false));
                written.Add(path);
            }

            Output.Json(new { written, skipped });
            return Task.FromResult(ExitCodes.Ok);
        });

        return install;
    }

    private static string StripFrontmatter(string text)
    {
        var normalized = text.Replace("\r\n", "\n");
        if (!normalized.StartsWith("---\n")) return normalized;
        var end = normalized.IndexOf("\n---", 4, StringComparison.Ordinal);
        if (end < 0) return normalized;
        var after = normalized.IndexOf('\n', end + 1);
        return after < 0 ? "" : normalized[(after + 1)..];
    }

    private static string LoadSkill()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var resourceName = "Umbraco.Community.BellaBoot.Templates.Drive.skill.SKILL.md";
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded template not found: {resourceName}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
