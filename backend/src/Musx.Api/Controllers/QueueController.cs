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

    public QueueController(PlayerSession session, PlaybackStore store)
    {
        this.session = session;
        this.store = store;
    }

    [HttpGet(Name = "GetQueue")]
    [EndpointSummary("Прочитать подтверждённую запись и версию очереди сеанса")]
    [ProducesResponseType<PlaybackQueue>(Status200OK, MediaTypeNames.Application.Json)]
    public PlaybackQueue GetQueue() => store.GetQueue(session.Id);

    [HttpPut("current", Name = "ActivatePreparation")]
    [Consumes(MediaTypeNames.Application.Json)]
    [EndpointSummary("Подтвердить переход после буферизации")]
    [ProducesResponseType<PlaybackQueue>(Status200OK, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesProblem(Status404NotFound)]
    [ProducesProblem(Status409Conflict)]
    [ProducesProblem(Status410Gone)]
    public PlaybackQueue ActivatePreparation([FromQuery, BindRequired] long revision, [FromBody] Activation request)
    {
        if (revision < 0 || string.IsNullOrWhiteSpace(request.PreparationId))
            throw new ApiException(ApiErrors.InvalidActivation);

        return store.Activate(session.Id, request.PreparationId, revision);
    }
}
