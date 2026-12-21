using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Umbraco.Community.BellaBoot.Drive.Core;

public static partial class Inputs
{
    /// <summary>
    /// JSON body from an option value: inline JSON text, "@path/to/file.json", or "-" for stdin.
    /// null/empty → null. Invalid JSON → CliException(Usage) with the parser message.
    /// </summary>
    public static JsonNode? ReadJson(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        value = value.Trim();

        string text;
        string source;
        if (value == "-")
        {
            source = "stdin";
            if (Console.IsInputRedirected)
            {
                // read raw bytes as UTF-8: Console.In would use the OEM code page on Windows and mangle æøå
                using var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
                text = stdin.ReadToEnd();
            }
            else
            {
                text = Console.In.ReadToEnd();
            }
        }
        else if (value.StartsWith('@'))
        {
            var path = value[1..].Trim().Trim('"');
            source = path;
            if (!File.Exists(path))
                throw new CliException(ExitCodes.Usage, $"JSON file not found: {Path.GetFullPath(path)}");
            text = File.ReadAllText(path);
        }
        else
        {
            source = "inline value";
            text = value;
        }

        if (string.IsNullOrWhiteSpace(text))
            throw new CliException(ExitCodes.Usage, $"Expected JSON from {source} but it was empty.");

        try
        {
            return JsonNode.Parse(text, documentOptions: JsonDefaults.DocumentOptions);
        }
        catch (JsonException e)
        {
            var hint = source == "inline value" ? " (tip: pass @file.json or - for stdin to avoid shell quoting issues)" : "";
            throw new CliException(ExitCodes.Usage, $"Invalid JSON in {source}: {e.Message}{hint}");
        }
    }

    /// <summary>
    /// Parses repeated "key=value" strings. Value may itself contain '='. A value that parses as JSON
    /// is kept as text anyway (callers decide). Missing '=' → CliException(Usage).
    /// </summary>
    public static Dictionary<string, string?> ParsePairs(IEnumerable<string>? pairs)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (pairs is null) return result;
        foreach (var pair in pairs)
        {
            if (pair is null) continue;
            var eq = pair.IndexOf('=');
            if (eq < 0)
                throw new CliException(ExitCodes.Usage, $"Expected key=value but got '{pair}'.");
            var key = pair[..eq].Trim();
            if (key.Length == 0)
                throw new CliException(ExitCodes.Usage, $"Missing key in '{pair}' (expected key=value).");
            result[key] = pair[(eq + 1)..];
        }
        return result;
    }

    /// <summary>True for an 8-4-4-4-12 hex string (any version bits — Umbraco GUIDs are not RFC 4122).</summary>
    public static bool IsGuid(string? value) => value is not null && GuidRegex().IsMatch(value);

    [GeneratedRegex("^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$")]
    private static partial Regex GuidRegex();
}
