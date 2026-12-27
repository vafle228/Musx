using System.Net.Mime;
using Microsoft.AspNetCore.Mvc;
using Musx.Api.Filters;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Api.OpenApi;
using Musx.Api.Services;
using static Microsoft.AspNetCore.Http.StatusCodes;

namespace Musx.Api.Controllers;

[ApiController]
[Route("admin/recognition")]
[Tags("Administration")]
[ServiceFilter<AccountSession>(Order = -2)]
[ServiceFilter<AdministratorSession>(Order = -1)]
public sealed class RecognitionController : ControllerBase
{
    private readonly RecordingAdministration administration;

    public RecognitionController(RecordingAdministration administration)
    {
        this.administration = administration;
    }

    [HttpGet(Name = "GetRecognition")]
    [EndpointSummary("Получить состояние распознавания, результаты контроля и историю решений")]
    [ProducesResponseType<RecognitionDashboard>(Status200OK, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status401Unauthorized)]
    [ProducesProblem(Status403Forbidden)]
    public Task<RecognitionDashboard> DashboardAsync([FromQuery] bool history, [FromQuery] int? offset,
        CancellationToken token) =>
        administration.DashboardAsync(history, Math.Max(0, offset ?? 0), token);

    [HttpGet("pair", Name = "GetReviewPair")]
    [EndpointSummary("Выбрать контрольную пару или показать прогноз для разбора")]
    [ProducesResponseType<ReviewProgress>(Status200OK, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status401Unauthorized)]
    [ProducesProblem(Status403Forbidden)]
    public Task<ReviewProgress> PairAsync([FromQuery] bool review,
        [FromQuery] bool skipped, CancellationToken token) =>
        administration.NextAsync(review, skipped, token);

    [HttpPost("labels", Name = "SaveReviewLabel")]
    [Consumes(MediaTypeNames.Application.Json)]
    [EndpointSummary("Сохранить ответ проверяющего или явно применить ручное решение")]
    [ProducesResponseType(Status204NoContent)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesProblem(Status401Unauthorized)]
    [ProducesProblem(Status403Forbidden)]
    [ProducesProblem(Status409Conflict)]
    public async Task<IActionResult> LabelAsync([FromBody] PairLabel label, CancellationToken token)
    {
        await administration.LabelAsync(label, token);
        return NoContent();
    }

    [HttpPost("actions", Name = "ControlRecognition")]
    [Consumes(MediaTypeNames.Application.Json)]
    [EndpointSummary("Изменить режим, приостановить решения версии, откатить решение или повторить задание")]
    [ProducesResponseType(Status204NoContent)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesProblem(Status401Unauthorized)]
    [ProducesProblem(Status403Forbidden)]
    [ProducesProblem(Status409Conflict)]
    public async Task<IActionResult> ChangeAsync([FromBody] RecordingAction action, CancellationToken token)
    {
        await administration.ExecuteAsync(action, token);
        return NoContent();
    }
}
