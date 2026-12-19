using System.Net.Mime;
using Microsoft.AspNetCore.Mvc;
using Musx.Api.Exceptions;
using Musx.Api.Filters;
using Musx.Api.Models.Requests;
using Musx.Api.OpenApi;
using Musx.Api.Services;
using static Microsoft.AspNetCore.Http.StatusCodes;

namespace Musx.Api.Controllers;

[ApiController]
[Route("queue/plays")]
[Tags("Playback")]
[ServiceFilter<PlayerSession>]
public sealed class GuestPlaysController : ControllerBase
{
    private readonly PlayerSession session;
    private readonly HistoryService history;

    public GuestPlaysController(PlayerSession session, HistoryService history)
    {
        this.session = session;
        this.history = history;
    }

    [HttpPut("{playId}", Name = "RecordGuestPlayback")]
    [Consumes(MediaTypeNames.Application.Json)]
    [EndpointSummary("Учесть прослушивание в гостевой очереди")]
    [ProducesResponseType(Status204NoContent)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesProblem(Status401Unauthorized)]
    [ProducesProblem(Status404NotFound)]
    [ProducesProblem(Status409Conflict)]
    [ProducesProblem(Status422UnprocessableEntity)]
    public async Task<IActionResult> RecordGuestPlaybackAsync(
        Guid playId, [FromBody] PlaySample sample, CancellationToken cancellationToken)
    {
        if (!session.Owner.Guest)
            throw new ApiException(ApiErrors.Unauthorized);

        await history.RecordAsync(session.Owner, playId, sample, cancellationToken);

        return NoContent();
    }
}
