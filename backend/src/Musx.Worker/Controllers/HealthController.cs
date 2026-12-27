using Microsoft.AspNetCore.Mvc;

namespace Musx.Worker.Controllers;

[ApiController]
public sealed class HealthController : ControllerBase
{
    [HttpGet("health")]
    public IActionResult Check([FromServices] WorkerState state) =>
        state.Healthy ? Ok() : StatusCode(StatusCodes.Status503ServiceUnavailable);
}
