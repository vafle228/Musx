using System.Net.Mime;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Musx.Api.Exceptions;
using Musx.Api.Filters;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Api.OpenApi;
using Musx.Api.Services;
using static Microsoft.AspNetCore.Http.StatusCodes;

namespace Musx.Api.Controllers;

[ApiController]
[Route("queue")]
[Tags("Playback")]
[ServiceFilter<PlayerSession>]
[ProducesProblem(Status401Unauthorized)]
public sealed class QueueController : ControllerBase
{
    private readonly PlayerSession session;
    private readonly PlaybackStore store;
    private readonly QueueService queue;
    private readonly PreparationService preparations;

    public QueueController(PlayerSession session, PlaybackStore store, QueueService queue, PreparationService preparations)
    {
        this.session = session;
        this.store = store;
        this.queue = queue;
        this.preparations = preparations;
    }

    [HttpGet(Name = "GetQueue")]
    [EndpointSummary("Прочитать очередь слушателя и её версию")]
    [ProducesResponseType<PlaybackQueue>(Status200OK, MediaTypeNames.Application.Json)]
    public Task<PlaybackQueue> GetQueueAsync(CancellationToken cancellationToken) =>
        store.GetQueueAsync(session.Owner, cancellationToken);

    [HttpPost("refresh", Name = "RefreshWave")]
    [EndpointSummary("Обновить рекомендации после двух часов тишины")]
    [ProducesResponseType<PlaybackQueue>(Status200OK, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesProblem(Status409Conflict)]
    public Task<PlaybackQueue> RefreshAsync(
        [FromServices] WaveSettingsService settings, [FromQuery, BindRequired] long revision,
        [FromBody] RefreshWave request, CancellationToken cancellationToken) =>
        settings.RefreshAsync(session.Owner, revision, request, cancellationToken);

    [HttpPut("current", Name = "ActivatePreparation")]
    [Consumes(MediaTypeNames.Application.Json)]
    [EndpointSummary("Подтвердить переход после буферизации")]
    [ProducesResponseType<PlaybackQueue>(Status200OK, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesProblem(Status404NotFound)]
    [ProducesProblem(Status409Conflict)]
    [ProducesProblem(Status410Gone)]
    public Task<PlaybackQueue> ActivatePreparationAsync(
        [FromQuery, BindRequired] long revision, [FromBody] Activation request, CancellationToken cancellationToken)
    {
        if (revision < 0 || string.IsNullOrWhiteSpace(request.PreparationId))
            throw new ApiException(ApiErrors.InvalidActivation);

        return preparations.ActivateAsync(session.Owner, revision, request, cancellationToken);
    }

    [HttpPost("entries", Name = "Enqueue")]
    [EndpointSummary("Поставить трек следующим или в конец очереди")]
    [ProducesResponseType<PlaybackQueue>(Status200OK, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesProblem(Status409Conflict)]
    [ProducesProblem(Status422UnprocessableEntity)]
    [ProducesProblem(Status429TooManyRequests)]
    [ProducesProblem(Status503ServiceUnavailable)]
    public Task<PlaybackQueue> EnqueueAsync(
        [FromQuery, BindRequired] long revision, [FromBody] EnqueueRequest request, CancellationToken cancellationToken) =>
        queue.EnqueueAsync(session.Owner, revision, request, cancellationToken);

    [HttpPatch("entries/{entryId}", Name = "MoveEntry")]
    [EndpointSummary("Переместить запись перед другой записью или в конец")]
    [ProducesResponseType<PlaybackQueue>(Status200OK, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesProblem(Status404NotFound)]
    [ProducesProblem(Status409Conflict)]
    public Task<PlaybackQueue> MoveEntryAsync(
        string entryId, [FromQuery, BindRequired] long revision, [FromBody] MoveRequest request,
        CancellationToken cancellationToken) =>
        queue.EditAsync(session.Owner, revision, entryId, request, cancellationToken);

    [HttpDelete("entries/{entryId}", Name = "RemoveEntry")]
    [EndpointSummary("Убрать одну будущую позицию")]
    [ProducesResponseType<PlaybackQueue>(Status200OK, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesProblem(Status404NotFound)]
    [ProducesProblem(Status409Conflict)]
    public Task<PlaybackQueue> RemoveEntryAsync(
        string entryId, [FromQuery, BindRequired] long revision, CancellationToken cancellationToken) =>
        queue.EditAsync(session.Owner, revision, entryId, null, cancellationToken);

    [HttpPost("shuffle", Name = "ShuffleQueue")]
    [EndpointSummary("Перемешать все следующие записи, включая добавленные вручную")]
    [ProducesResponseType<PlaybackQueue>(Status200OK, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesProblem(Status409Conflict)]
    public Task<PlaybackQueue> ShuffleAsync([FromQuery, BindRequired] long revision, CancellationToken cancellationToken) =>
        queue.ShuffleAsync(session.Owner, revision, cancellationToken);

    [HttpPost("feedback", Name = "ReduceSimilar")]
    [EndpointSummary("Применить «Меньше такого» к текущей записи")]
    [ProducesResponseType<Feedback>(Status201Created, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesProblem(Status409Conflict)]
    public async Task<ActionResult<Feedback>> ReduceSimilarAsync(
        [FromQuery, BindRequired] long revision, [FromBody] FeedbackRequest request, CancellationToken cancellationToken)
    {
        var feedback = await queue.ReduceSimilarAsync(session.Owner, revision, request, cancellationToken);

        return StatusCode(Status201Created, feedback);
    }

    [HttpDelete("feedback/{feedbackId}", Name = "UndoFeedback")]
    [EndpointSummary("Отменить реакцию, сохранив последующие правки очереди")]
    [ProducesResponseType<PlaybackQueue>(Status200OK, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesProblem(Status404NotFound)]
    [ProducesProblem(Status409Conflict)]
    public Task<PlaybackQueue> UndoFeedbackAsync(
        Guid feedbackId, [FromQuery, BindRequired] long revision, CancellationToken cancellationToken) =>
        queue.UndoAsync(session.Owner, revision, feedbackId, cancellationToken);
}
