using System.Net.Mime;
using Microsoft.AspNetCore.Mvc;
using Musx.Api.Models.Requests;
using Musx.Api.OpenApi;
using Musx.Api.Services;
using static Microsoft.AspNetCore.Http.StatusCodes;

namespace Musx.Api.Controllers;

[ApiController]
[Route("password-resets")]
[Tags("Access")]
[Consumes(MediaTypeNames.Application.Json)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesProblem(Status400BadRequest)]
[ProducesProblem(Status429TooManyRequests)]
public sealed class PasswordResetController : ControllerBase
{
    private readonly PasswordResetQueue queue;
    private readonly PasswordResetService resets;

    public PasswordResetController(PasswordResetQueue queue, PasswordResetService resets)
    {
        this.queue = queue;
        this.resets = resets;
    }

    [HttpPost(Name = "RequestPasswordReset")]
    [EndpointSummary("Запросить письмо со ссылкой на смену пароля")]
    [EndpointDescription("Ответ одинаков для всех корректных адресов. Последняя одноразовая ссылка действует один час.")]
    [ProducesResponseType(Status202Accepted)]
    [ProducesProblem(Status503ServiceUnavailable)]
    public IActionResult RequestPasswordReset([FromBody] ResetRequest request)
    {
        queue.Enqueue(request.Email);

        return Accepted();
    }

    [HttpPost("confirm", Name = "ResetPassword")]
    [EndpointSummary("Задать новый пароль и завершить все прежние сеансы")]
    [ProducesResponseType(Status204NoContent)]
    [ProducesProblem(Status410Gone)]
    public async Task<IActionResult> ResetPasswordAsync([FromBody] ResetConfirmation request, CancellationToken cancellationToken)
    {
        await resets.ConfirmAsync(request, cancellationToken);

        return NoContent();
    }
}
