using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Umbraco.Community.BellaBoot.Drive.Core;

/// <summary>
/// stdout = JSON only (so agents can pipe it). Human notes/progress go to stderr via Info.
/// Errors: stderr gets {"error": message, "status": code?, "details": ...}.
/// </summary>
public static class Output
{
    private static int _encodingSet;

    /// <summary>Set by CommandRunner from GlobalOptions.Compact.</summary>
    public static bool Compact { get; set; }

    public static void Json(JsonNode? node)
    {
        EnsureUtf8();
        Console.Out.WriteLine(Serialize(node));
        Console.Out.Flush();
    }

    /// <summary>Serializes with System.Text.Json (camelCase, nulls omitted) then prints.</summary>
    public static void Json(object? value)
    {
        if (value is null or JsonNode)
        {
            Json(value as JsonNode);
            return;
        }
        EnsureUtf8();
        Console.Out.WriteLine(JsonSerializer.Serialize(value, value.GetType(), JsonDefaults.ForOutput));
        Console.Out.Flush();
    }

    public static void Info(string message)
    {
        EnsureUtf8();
        Console.Error.WriteLine(message);
    }

    public static void Error(string message, int? status = null, JsonNode? details = null)
    {
        EnsureUtf8();
        var obj = new JsonObject { ["error"] = message };
        if (status is not null) obj["status"] = status.Value;
        if (details is not null) obj["details"] = details.DeepClone(); // may still belong to an ApiResponse tree
        Console.Error.WriteLine(Serialize(obj));
        Console.Error.Flush();
    }

    internal static string Serialize(JsonNode? node)
        => node is null ? "null" : node.ToJsonString(JsonDefaults.ForOutput);

    /// <summary>
    /// Make the real console speak UTF-8 so Danish text survives piping. Writers replaced via Console.SetOut
    /// (tests) are left untouched by the runtime.
    /// </summary>
    private static void EnsureUtf8()
    {
        if (Interlocked.Exchange(ref _encodingSet, 1) == 1) return;
        try
        {
            if (Console.OutputEncoding.CodePage != 65001)
                Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }
        catch
        {
            // no console attached / not permitted: keep whatever we have
        }
    }
}
