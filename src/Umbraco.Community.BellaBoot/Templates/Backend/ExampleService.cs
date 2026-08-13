using {ns}.Backend.Services;

namespace {ns}.Backend.Services.Implementation;

public class ExampleService : IExampleService
{
    public Task<string> GetExampleData()
        => Task.FromResult($"Example data from the backend: {Random.Shared.Next(10, 1000)}");
}
