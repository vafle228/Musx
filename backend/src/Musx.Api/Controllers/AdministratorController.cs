using System.Net.Mime;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Musx.Api.Extensions;
using Musx.Api.Filters;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Api.OpenApi;
using Musx.Api.Services;
using Musx.Api.Settings;
using Musx.Infrastructure.Persistence.Recognition;
using static Microsoft.AspNetCore.Http.StatusCodes;

namespace Musx.Api.Controllers;

[ApiController]
[Route("admin")]
[Tags("Administration")]
[ServiceFilter<AccountSession>(Order = -2)]
public sealed class AdministratorController : ControllerBase
{
    private readonly AccountSession session;
    private readonly AdministratorSession administrator;
    private readonly AdministratorStore administrators;
    private readonly TimeProvider clock;

    public AdministratorController(
        AccountSession session, AdministratorSession administrator, AdministratorStore administrators, TimeProvider clock)
    {
        this.session = session;
        this.administrator = administrator;
        this.administrators = administrators;
        this.clock = clock;
    }

    [HttpGet("access", Name = "GetAdministratorAccess")]
    [EndpointSummary("Проверить доступ к управлению распознаванием")]
    [ProducesResponseType<AdministratorAccess>(Status200OK, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status401Unauthorized)]
    public async Task<AdministratorAccess> AccessAsync(CancellationToken cancellationToken) =>
        new(await administrators.GrantIdAsync(session.Id, cancellationToken));

    [HttpGet("watch", Name = "WatchAdministratorAccess")]
    [ServiceFilter<AdministratorSession>(Order = -1)]
    [EndpointSummary("Следить за действием прав, чтобы остановить уже загруженный звук при отзыве")]
    [EndpointDescription("Поток отправляет точку каждые полсекунды. При закрытии клиент прекращает служебное воспроизведение.")]
    [ProducesResponseType<Stream>(Status200OK, MediaTypeNames.Text.Plain)]
    [ProducesProblem(Status401Unauthorized)]
    [ProducesProblem(Status403Forbidden)]
    public async Task WatchAsync([FromQuery] Guid grantId, CancellationToken cancellationToken)
    {
        Response.ContentType = MediaTypeNames.Text.Plain;
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers["X-Accel-Buffering"] = "no";

        while (grantId == administrator.GrantId
            && await administrators.IsCurrentAsync(session.Id, grantId, session.TokenHash, cancellationToken))
        {
            await Response.WriteAsync(".", cancellationToken);
            await Response.Body.FlushAsync(cancellationToken);
            await Task.Delay(ReviewPlayback.AccessInterval, clock, cancellationToken);
        }
    }

    [HttpPost("listen", Name = "PrepareReviewTrack")]
    [ServiceFilter<AdministratorSession>(Order = -1)]
    [Consumes(MediaTypeNames.Application.Json)]
    [EndpointSummary("Подготовить служебное прослушивание через собственное подключение администратора")]
    [ProducesResponseType<Media>(Status200OK, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesProblem(Status401Unauthorized)]
    [ProducesProblem(Status403Forbidden)]
    [ProducesProblem(Status422UnprocessableEntity)]
    [ProducesProblem(Status503ServiceUnavailable)]
    public Task<Media> PrepareAsync(
        [FromBody] ReviewTrack request,
        [FromServices] ReviewPlayback playback,
        [FromServices] IOptions<PlaybackSettings> settings,
        CancellationToken cancellationToken) =>
        playback.PrepareAsync(session, administrator.GrantId, Request.GetPublicBaseUrl(settings.Value),
            request.TrackId, cancellationToken);
}
