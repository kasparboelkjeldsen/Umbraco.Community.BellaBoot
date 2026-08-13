using Microsoft.Extensions.DependencyInjection;
using {ns}.Backend.Services;
using {ns}.Backend.Services.Implementation;
using Umbraco.Cms.Core.Composing;

namespace {ns}.Backend.Composers;

public class ServiceComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder)
    {
        builder.Services.AddScoped<IExampleService, ExampleService>();
    }
}
