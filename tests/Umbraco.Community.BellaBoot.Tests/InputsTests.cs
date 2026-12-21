using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Tests;

public class InputsTests
{
    [Fact]
    public void ReadJson_parses_inline_json()
    {
        var node = Inputs.ReadJson("""{"name":"x","n":3}""");

        Assert.Equal("x", (string?)node!["name"]);
        Assert.Equal(3, (int)node["n"]!);
    }

    [Fact]
    public void ReadJson_reads_at_file()
    {
        var path = Path.Combine(Path.GetTempPath(), "bellaboot-drive-input-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, """{"fromFile":true}""");
        try
        {
            var node = Inputs.ReadJson("@" + path);
            Assert.True((bool)node!["fromFile"]!);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ReadJson_invalid_json_is_a_usage_error()
    {
        var ex = Assert.Throws<CliException>(() => Inputs.ReadJson("{not json"));

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
    }

    [Fact]
    public void ReadJson_null_returns_null() => Assert.Null(Inputs.ReadJson(null));

    [Fact]
    public void ParsePairs_splits_on_first_equals_only()
    {
        var pairs = Inputs.ParsePairs(["a=b=c", "x=1"]);

        Assert.Equal("b=c", pairs["a"]);
        Assert.Equal("1", pairs["x"]);
    }

    [Fact]
    public void ParsePairs_without_equals_is_a_usage_error()
    {
        var ex = Assert.Throws<CliException>(() => Inputs.ParsePairs(["novalue"]));

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
    }

    [Theory]
    [InlineData("42d9a83d-5d30-5407-d6d2-be57b1161476", true)] // not RFC 4122 (version nibble 5, variant d)
    [InlineData("nope", false)]
    [InlineData(null, false)]
    public void IsGuid_matches_umbraco_style_guids(string? value, bool expected) => Assert.Equal(expected, Inputs.IsGuid(value));
}
