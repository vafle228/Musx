using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using Microsoft.AspNetCore.Mvc;
using Musx.Api.Exceptions;
using Musx.Api.Filters;
using Musx.Api.Models;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Api.OpenApi;
using Musx.Api.Services;
using static Microsoft.AspNetCore.Http.StatusCodes;

namespace Musx.Api.Controllers;

[ApiController]
[Route("history")]
[Tags("Library")]
[ServiceFilter<AccountSession>]
[ProducesProblem(Status400BadRequest)]
[ProducesProblem(Status401Unauthorized)]
public sealed class HistoryController : ControllerBase
{
    private readonly AccountSession session;
    private readonly HistoryService history;

    public HistoryController(AccountSession session, HistoryService history)
    {
        this.session = session;
        this.history = history;
    }

    [HttpGet(Name = "GetHistory")]
    [EndpointSummary("Показать историю от новых запусков к старым")]
    [ProducesResponseType<HistoryPage>(Status200OK, MediaTypeNames.Application.Json)]
    public Task<HistoryPage> GetHistoryAsync(
        CancellationToken cancellationToken,
        [FromQuery, Range(1, 100)] int limit = 20,
        [FromQuery] string? cursor = null)
    {
        if (cursor is null && Request.Query.ContainsKey(nameof(cursor)))
            throw new ApiException(ApiErrors.InvalidRequest);

        return history.GetPageAsync(session.Id, limit, cursor, cancellationToken);
    }

    [HttpPut("{playId}", Name = "RecordPlayback")]
    [Consumes(MediaTypeNames.Application.Json)]
    [EndpointSummary("Записать старт или обновить время прослушивания")]
    [EndpointDescription("Для записи с устройства передайте offline=true, исходное время startedAt и тот же playId при повторе. Указывать preparationId не нужно.")]
    [ProducesResponseType(Status204NoContent)]
    [ProducesProblem(Status404NotFound)]
    [ProducesProblem(Status409Conflict)]
    [ProducesProblem(Status422UnprocessableEntity)]
    public async Task<IActionResult> RecordPlaybackAsync(
        Guid playId,
        [FromBody] PlaySample sample,
        CancellationToken cancellationToken)
    {
        await history.RecordAsync(new PlaybackOwner(session.Id), playId, sample, cancellationToken);

        return NoContent();
    }
}
