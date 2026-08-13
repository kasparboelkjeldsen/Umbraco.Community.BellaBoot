using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using {ns}.Backend.Services;
using Umbraco.Cms.Api.Common.Attributes;
using Umbraco.Cms.Api.Common.Filters;
using Umbraco.Cms.Core;
using Umbraco.Cms.Web.Common.Authorization;

namespace {ns}.Backend.Controllers;

[ApiController]
[ApiVersion("1.0")]
[MapToApi("{name}-api-v1")]
[Authorize(Policy = AuthorizationPolicies.BackOfficeAccess)]
[JsonOptionsName(Constants.JsonOptionsNames.BackOffice)]
[Route("api/v{version:apiVersion}/{namelower}")]
public class ExampleController : Controller
{
    private readonly IExampleService _exampleService;

    public ExampleController(IExampleService exampleService)
        => _exampleService = exampleService;

    [HttpGet("example")]
    [MapToApiVersion("1.0")]
    [ProducesResponseType(typeof(string), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetExampleData()
        => Ok(await _exampleService.GetExampleData());
}
