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
using static Microsoft.AspNetCore.Http.StatusCodes;

namespace Musx.Api.Controllers;

[ApiController]
[Route("preparations")]
[Tags("Playback")]
[ServiceFilter<PlayerSession>]
[ProducesProblem(Status401Unauthorized)]
public sealed class PreparationsController : ControllerBase
{
    private readonly PlayerSession session;
    private readonly PreparationService preparations;
    private readonly PlaybackTickets tickets;
    private readonly PlaybackSettings settings;

    public PreparationsController(
        PlayerSession session,
        PreparationService preparations,
        PlaybackTickets tickets,
        IOptions<PlaybackSettings> settings)
    {
        this.session = session;
        this.preparations = preparations;
        this.tickets = tickets;
        this.settings = settings.Value;
    }

    [HttpPost(Name = "PrepareAudio")]
    [Consumes(MediaTypeNames.Application.Json)]
    [EndpointSummary("Подготовить звук для воспроизведения или загрузки на устройство")]
    [EndpointDescription("Для ручной замены публикации в entry или previous передайте target.trackId подтверждённой копии. " +
        "Для entry сохраните target.entryId. Замена несовместима с preload и advanceCount. " +
        "Для загрузки передайте target.type=download и target.trackId. Скачайте media.url целиком без подтверждения перехода по очереди.")]
    [ProducesResponseType<Preparation>(Status201Created, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesProblem(Status404NotFound)]
    [ProducesProblem(Status409Conflict)]
    [ProducesProblem(Status422UnprocessableEntity)]
    [ProducesProblem(Status503ServiceUnavailable)]
    public async Task<ActionResult<Preparation>> PrepareAudioAsync(
        [FromBody] PrepareRequest request,
        CancellationToken cancellationToken)
    {
        var baseUrl = Request.GetPublicBaseUrl(settings);
        var preparation = await preparations.PrepareAsync(session.Owner, baseUrl, request, cancellationToken);

        return Created($"{baseUrl}/preparations/{preparation.PreparationId}", preparation);
    }

    [HttpDelete("{preparationId}", Name = "CancelPreparation")]
    [EndpointSummary("Отменить подготовку и отозвать ссылку")]
    [ProducesResponseType(Status204NoContent)]
    [ProducesProblem(Status404NotFound)]
    [ProducesProblem(Status409Conflict)]
    [ProducesProblem(Status410Gone)]
    public async Task<IActionResult> CancelPreparationAsync([FromRoute] string preparationId, CancellationToken cancellationToken)
    {
        await tickets.CancelAsync(session.Owner, preparationId, cancellationToken);

        return NoContent();
    }
}
