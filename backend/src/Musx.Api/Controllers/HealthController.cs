using System.Net.Mime;
using Microsoft.AspNetCore.Mvc;
using Musx.Api.Models.Responses;

namespace Musx.Api.Controllers;

[ApiController]
[Route("health")]
[Tags("Musx.Api")]
public sealed class HealthController : ControllerBase
{
    [HttpGet(Name = "GetHealth")]
    [EndpointSummary("Проверить, что API отвечает")]
    [ProducesResponseType<HealthResponse>(StatusCodes.Status200OK, MediaTypeNames.Application.Json)]
    public HealthResponse GetHealth() => new("ok");
}
