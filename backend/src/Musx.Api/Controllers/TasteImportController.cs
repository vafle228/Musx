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
[Route("imports/yandex")]
[Tags("Library")]
[ServiceFilter<AccountSession>]
[ProducesProblem(Status401Unauthorized)]
public sealed class TasteImportController : ControllerBase
{
    private readonly AccountSession account;
    private readonly TasteImportService imports;

    public TasteImportController(AccountSession account, TasteImportService imports)
    {
        this.account = account;
        this.imports = imports;
    }

    [HttpGet(Name = "GetYandexImport")]
    [EndpointSummary("Проверить наличие данных, перенесённых из Яндекс Музыки")]
    [ProducesResponseType<TasteImportStatus>(Status200OK, MediaTypeNames.Application.Json)]
    public Task<TasteImportStatus> GetAsync(CancellationToken cancellationToken) =>
        imports.GetAsync(account.Id, cancellationToken);

    [HttpPost(Name = "ImportYandexTaste")]
    [Consumes(MediaTypeNames.Application.Json)]
    [EndpointSummary("Однократно перенести выбранные данные из Яндекс Музыки")]
    [EndpointDescription("Выберите хотя бы одну категорию. Результаты содержат только выбранные категории. Повторный импорт сохраняет ручные изменения.")]
    [ProducesResponseType<TasteImportResult>(Status200OK, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesProblem(Status409Conflict)]
    [ProducesProblem(Status422UnprocessableEntity)]
    [ProducesProblem(Status429TooManyRequests)]
    public Task<TasteImportResult> ImportAsync([FromBody] TasteImportRequest request, CancellationToken cancellationToken) =>
        imports.ImportAsync(account.Id, request, cancellationToken);

    [HttpDelete(Name = "DeleteYandexImport")]
    [EndpointSummary("Удалить импорт из Яндекс Музыки, сохранив собственные действия слушателя")]
    [ProducesResponseType<TasteImportStatus>(Status200OK, MediaTypeNames.Application.Json)]
    public Task<TasteImportStatus> DeleteAsync(CancellationToken cancellationToken) =>
        imports.DeleteAsync(account.Id, cancellationToken);
}
