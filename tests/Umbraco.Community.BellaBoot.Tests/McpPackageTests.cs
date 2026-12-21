using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Tests;

public class McpPackageTests
{
    private const string Abort = "Assertion failed: !(handle->flags & UV_HANDLE_CLOSING), file src\\win\\async.c, line 76\n";

    [Theory]
    [InlineData(0, "")]
    [InlineData(127, Abort)]
    [InlineData(-1073740791, Abort)]
    public void Complete_output_succeeds_even_when_node_aborts_on_exit(int exitCode, string stderr)
        => Assert.Equal("{\"total\":1}", McpPackage.Interpret(exitCode, "{\"total\":1}", stderr));

    [Theory]
    [InlineData(1)]
    [InlineData(127)]
    public void Http_status_decides_the_exit_code(int exitCode)
    {
        var e = Assert.Throws<ApiException>(() => McpPackage.Interpret(exitCode, "{\"title\":\"Not Found\",\"status\":404}",
            "Error in tool get-x: UmbracoApiError (HTTP 404)\n" + Abort));
        Assert.Equal(ExitCodes.NotFound, e.ExitCode);
    }

    [Fact]
    public void Validation_errors_are_usage_errors()
        => Assert.Equal(ExitCodes.Usage, Assert.Throws<CliException>(() =>
            McpPackage.Interpret(127, "", "Input validation error: Invalid arguments for tool x: id\n" + Abort)).ExitCode);

    [Fact]
    public void Unknown_tool_is_not_found()
        => Assert.Equal(ExitCodes.NotFound, Assert.Throws<CliException>(() =>
            McpPackage.Interpret(1, "", "Tool 'x' not found. Use --list-tools to see available tools.")).ExitCode);

    [Fact]
    public void A_crash_without_the_known_abort_is_an_error()
        => Assert.Throws<CliException>(() => McpPackage.Interpret(134, "{\"total\":1}", "FATAL ERROR: out of memory"));

    [Fact]
    public void Tool_table_is_split_by_column_position()
    {
        var tools = McpPackage.ParseToolTable(
            "Name  | Collection | Slices    | RO | Destr | Description\n" +
            "------+------------+-----------+----+-------+------------\n" +
            "get-a | culture    | list,tree | Y  | N     | a | b      \n");
        Assert.Single(tools);
        Assert.Equal("get-a", (string?)tools[0]!["name"]);
        Assert.Equal("a | b", (string?)tools[0]!["description"]);
        Assert.Equal(2, tools[0]!["slices"]!.AsArray().Count);
        Assert.True((bool)tools[0]!["readOnly"]!);
        Assert.False((bool)tools[0]!["destructive"]!);
    }
}
