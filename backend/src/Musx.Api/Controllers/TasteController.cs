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
[Route("taste")]
[Tags("Taste")]
[ServiceFilter<AccountSession>]
[ProducesProblem(Status400BadRequest)]
[ProducesProblem(Status401Unauthorized)]
public sealed class TasteController : ControllerBase
{
    private readonly AccountSession session;
    private readonly TasteService taste;
    private readonly TasteCatalog catalog;

    public TasteController(AccountSession session, TasteService taste, TasteCatalog catalog)
    {
        this.session = session;
        this.taste = taste;
        this.catalog = catalog;
    }

    [HttpGet(Name = "GetTaste")]
    [EndpointSummary("Получить подтверждённый музыкальный вкус и черновик слушателя")]
    [ProducesResponseType<TasteState>(Status200OK, MediaTypeNames.Application.Json)]
    public Task<TasteState> GetAsync(CancellationToken cancellationToken) =>
        taste.GetAsync(session.Id, cancellationToken);

    [HttpPost("search", Name = "SearchTasteExamples")]
    [Consumes(MediaTypeNames.Application.Json)]
    [EndpointSummary("Найти примеры для настройки вкуса без подготовки звука")]
    [EndpointDescription("Пустая строка возвращает девять стартовых обложек. Исполнителя можно выбрать по его треку.")]
    [ProducesResponseType<SearchPage>(Status200OK, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status429TooManyRequests)]
    [ProducesProblem(Status503ServiceUnavailable)]
    public Task<SearchPage> SearchAsync([FromBody] TasteSearch request, CancellationToken cancellationToken) =>
        catalog.SearchAsync(session.Id, request.Query, cancellationToken);

    [HttpPut(Name = "ChangeTaste")]
    [Consumes(MediaTypeNames.Application.Json)]
    [EndpointSummary("Изменить настройку вкуса с проверкой версии")]
    [EndpointDescription("rate принимает kind, trackId и answer. like добавляет пример, less_similar доступно " +
        "только для трека, unknown снимает оценку. toggle переключает пример по kind и trackId. " +
        "examples и cards меняют шаг, answer оценивает или пропускает текущую карточку. " +
        "undo отменяет ответ в текущей серии карточек, пока undoCount больше нуля. " +
        "undo_transfer возвращает трек на прежнее место после последнего переноса между списками. " +
        "finish подтверждает выбор, в том числе пустой, " +
        "skip убирает приглашение или отменяет редактирование, reset удаляет выбор и черновик.")]
    [ProducesResponseType<TasteState>(Status200OK, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status409Conflict)]
    [ProducesProblem(Status422UnprocessableEntity)]
    public Task<TasteState> ChangeAsync([FromBody] TasteChange change, CancellationToken cancellationToken) =>
        taste.ChangeAsync(session.Id, change, cancellationToken);
}
