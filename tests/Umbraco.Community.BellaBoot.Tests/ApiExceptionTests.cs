using Umbraco.Community.BellaBoot.Drive.Core;

namespace Umbraco.Community.BellaBoot.Tests;

public class ApiExceptionTests
{
    [Theory]
    [InlineData(401, ExitCodes.Auth)]
    [InlineData(403, ExitCodes.Auth)]
    [InlineData(404, ExitCodes.NotFound)]
    [InlineData(400, ExitCodes.ApiError)]
    [InlineData(409, ExitCodes.ApiError)]
    [InlineData(500, ExitCodes.ApiError)]
    public void ExitCode_is_mapped_from_status(int status, int expected)
    {
        var ex = new ApiException(status, "msg");

        Assert.Equal(status, ex.StatusCode);
        Assert.Equal(expected, ex.ExitCode);
    }
}
