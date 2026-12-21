using Umbraco.Cms.Core.Composing;
#if NET11_0_OR_GREATER
using Umbraco.Cms.Api.Common.OpenApi;
#else
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;
using Umbraco.Cms.Api.Management.OpenApi;
#endif

namespace {ns}.Backend.Composers;

// Umbraco 19 (net11.0) generates OpenAPI with Microsoft.AspNetCore.OpenApi and serves the
// document at /umbraco/openapi/{name}-api-v1.json; Umbraco 17.5–18 (net10.0) use Swashbuckle
// at /umbraco/swagger/{name}-api-v1/swagger.json. bellaboot generate finds either.
#if NET11_0_OR_GREATER
public class SwaggerComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder)
        => builder.AddBackOfficeOpenApiDocument("{name}-api-v1", document => document.WithTitle("{name} v1"));
}
#else
public class SecurityRequirementsOperationFilter : BackOfficeSecurityRequirementsOperationFilterBase
{
    protected override string ApiName => "{name}-api-v1";
}

public class ConfigureSwaggerGenOptions : IConfigureOptions<SwaggerGenOptions>
{
    public void Configure(SwaggerGenOptions options)
    {
        options.SwaggerDoc("{name}-api-v1", new OpenApiInfo { Title = "{name} v1", Version = "1.0" });
        options.OperationFilter<SecurityRequirementsOperationFilter>();
    }
}

public class SwaggerComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder)
        => builder.Services.ConfigureOptions<ConfigureSwaggerGenOptions>();
}
#endif
