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
[Route("taste/preview")]
[Tags("Taste")]
[ServiceFilter<AccountSession>]
public sealed class TastePreviewController : ControllerBase
{
    private readonly AccountSession session;
    private readonly TastePreviewService previews;
    private readonly PlaybackSettings settings;

    public TastePreviewController(AccountSession session, TastePreviewService previews, IOptions<PlaybackSettings> settings)
    {
        this.session = session;
        this.previews = previews;
        this.settings = settings.Value;
    }

    [HttpPost(Name = "PreviewTasteTrack")]
    [Consumes(MediaTypeNames.Application.Json)]
    [EndpointSummary("Подготовить превью трека при настройке вкуса")]
    [EndpointDescription("Временная ссылка даёт доступ к аудио. Плеер начинает со startSeconds и играет " +
        "durationSeconds, максимум 15 секунд. Подтвердить переход по этой ссылке нельзя.")]
    [ProducesResponseType<TastePreview>(Status200OK, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesProblem(Status401Unauthorized)]
    [ProducesProblem(Status422UnprocessableEntity)]
    [ProducesProblem(Status503ServiceUnavailable)]
    public Task<TastePreview> PreviewAsync([FromBody] TastePreviewRequest request, CancellationToken cancellationToken) =>
        previews.PreviewAsync(session.Id, Request.GetPublicBaseUrl(settings), request.TrackId, cancellationToken);
}
