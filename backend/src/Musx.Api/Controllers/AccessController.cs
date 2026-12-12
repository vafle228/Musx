using System.Net.Mime;
using Microsoft.AspNetCore.Mvc;
using Musx.Api.Filters;
using Musx.Api.Models;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Api.OpenApi;
using Musx.Api.Services;
using static Microsoft.AspNetCore.Http.StatusCodes;

namespace Musx.Api.Controllers;

[ApiController]
[Tags("Access")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AccessController : ControllerBase
{
    private readonly AccountService accounts;
    private readonly SessionService sessions;
    private readonly AccountSession session;

    public AccessController(AccountService accounts, SessionService sessions, AccountSession session)
    {
        this.accounts = accounts;
        this.sessions = sessions;
        this.session = session;
    }

    [HttpPost("accounts", Name = "Register")]
    [Consumes(MediaTypeNames.Application.Json)]
    [EndpointSummary("Создать аккаунт и войти")]
    [ProducesResponseType<Session>(Status201Created, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesProblem(Status409Conflict)]
    [ProducesProblem(Status429TooManyRequests)]
    public async Task<ActionResult<Session>> RegisterAsync(
        [FromBody] Registration request,
        CancellationToken cancellationToken)
    {
        var result = await accounts.RegisterAsync(request, cancellationToken);

        return StatusCode(Status201Created, result);
    }

    [HttpPost("session", Name = "Login")]
    [Consumes(MediaTypeNames.Application.Json)]
    [EndpointSummary("Войти по почте и паролю")]
    [ProducesResponseType<Session>(Status200OK, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesProblem(Status401Unauthorized)]
    [ProducesProblem(Status429TooManyRequests)]
    public Task<Session> LoginAsync([FromBody] Credentials request, CancellationToken cancellationToken) =>
        accounts.LoginAsync(request, cancellationToken);

    [HttpDelete("session", Name = "Logout")]
    [ServiceFilter<AccountSession>]
    [EndpointSummary("Завершить сеанс на этом устройстве")]
    [ProducesResponseType(Status204NoContent)]
    [ProducesProblem(Status401Unauthorized)]
    public async Task<IActionResult> LogoutAsync(CancellationToken cancellationToken)
    {
        await sessions.RevokeAsync(session.TokenHash, cancellationToken);

        return NoContent();
    }

    [HttpGet("me", Name = "GetProfile")]
    [ServiceFilter<AccountSession>]
    [Tags("Profile")]
    [EndpointSummary("Открыть профиль текущего слушателя")]
    [ProducesResponseType<Profile>(Status200OK, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status401Unauthorized)]
    public Task<Profile> GetProfileAsync(CancellationToken cancellationToken) =>
        accounts.GetProfileAsync(session.Id, cancellationToken);

    [HttpPatch("me", Name = "UpdateProfile")]
    [ServiceFilter<AccountSession>]
    [Tags("Profile")]
    [Consumes(MediaTypeNames.Application.Json)]
    [EndpointSummary("Сохранить имя и фото слушателя")]
    [EndpointDescription("Передайте имя, фото или оба поля. Имя не может быть пустым или null. Для фото передайте JPEG в формате data URL. Значение null удаляет фото.")]
    [ProducesResponseType<Profile>(Status200OK, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesProblem(Status401Unauthorized)]
    public Task<Profile> UpdateProfileAsync([FromBody] ProfileChange request, CancellationToken cancellationToken) =>
        accounts.UpdateProfileAsync(session.Id, request, cancellationToken);

    [HttpPut("me/appearance", Name = "UpdateAppearance")]
    [ServiceFilter<AccountSession>]
    [Tags("Profile")]
    [Consumes(MediaTypeNames.Application.Json)]
    [EndpointSummary("Сохранить тему, материал панелей и цвет акцента")]
    [ProducesResponseType(Status204NoContent)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesProblem(Status401Unauthorized)]
    public async Task<IActionResult> UpdateAppearanceAsync([FromBody] Appearance request, CancellationToken cancellationToken)
    {
        await accounts.UpdateAppearanceAsync(session.Id, request, cancellationToken);

        return NoContent();
    }
}
