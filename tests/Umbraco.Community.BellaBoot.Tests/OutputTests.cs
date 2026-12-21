using System.Text.Json.Nodes;
using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Tests;

[Collection(GlobalStateCollection.Name)]
public class OutputTests : IDisposable
{
    private readonly bool _compact = Output.Compact;

    public void Dispose() => Output.Compact = _compact;

    [Fact]
    public void Json_prints_valid_json_to_stdout_only()
    {
        Output.Compact = false;

        var (stdout, stderr) = ConsoleCapture.Run(() => Output.Json(new JsonObject { ["a"] = 1, ["b"] = new JsonArray(1, 2) }));

        Assert.Equal(1, (int)JsonNode.Parse(stdout)!["a"]!);
        Assert.Equal("", stderr);
    }

    [Fact]
    public void Compact_prints_a_single_line()
    {
        Output.Compact = true;

        var (stdout, _) = ConsoleCapture.Run(() => Output.Json(new JsonObject { ["a"] = 1, ["b"] = new JsonArray(1, 2) }));

        Assert.Single(stdout.Trim().Split('\n'));
        Assert.NotNull(JsonNode.Parse(stdout));
    }

    [Fact]
    public void Indented_output_spans_multiple_lines()
    {
        Output.Compact = false;

        var (stdout, _) = ConsoleCapture.Run(() => Output.Json(new JsonObject { ["a"] = 1, ["b"] = 2 }));

        Assert.True(stdout.Trim().Split('\n').Length > 1);
    }

    [Fact]
    public void Non_ascii_text_is_not_unicode_escaped()
    {
        Output.Compact = true;

        var (stdout, _) = ConsoleCapture.Run(() => Output.Json(new JsonObject { ["navn"] = "æøå" }));

        Assert.Contains("æøå", stdout);
        Assert.DoesNotContain("\\u00", stdout, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Object_overload_is_camel_cased_without_nulls()
    {
        Output.Compact = true;

        var (stdout, _) = ConsoleCapture.Run(() => Output.Json((object)new { UserName = "kaspar", Gone = (string?)null }));

        var json = JsonNode.Parse(stdout)!.AsObject();
        Assert.Equal("kaspar", (string?)json["userName"]);
        Assert.False(json.ContainsKey("gone"));
    }

    [Fact]
    public void Error_writes_json_with_error_property_to_stderr()
    {
        Output.Compact = true;

        var (stdout, stderr) = ConsoleCapture.Run(() => Output.Error("boom", 404));

        var json = JsonNode.Parse(stderr)!;
        Assert.Equal("boom", (string?)json["error"]);
        Assert.Equal(404, (int?)json["status"]);
        Assert.Equal("", stdout);
    }
}
