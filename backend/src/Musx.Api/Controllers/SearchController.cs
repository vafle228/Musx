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
[Route("search")]
[Tags("Catalog")]
[ServiceFilter<PlayerSession>]
public sealed class SearchController : ControllerBase
{
    private readonly SearchService search;
    private readonly PlayerSession session;

    public SearchController(SearchService search, PlayerSession session)
    {
        this.search = search;
        this.session = session;
    }

    [HttpPost(Name = "Search")]
    [Consumes(MediaTypeNames.Application.Json)]
    [EndpointSummary("Найти треки на YouTube и в подключённой Яндекс Музыке по тексту или ссылке")]
    [ProducesResponseType<SearchPage>(Status200OK, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesProblem(Status401Unauthorized)]
    [ProducesProblem(Status422UnprocessableEntity)]
    [ProducesProblem(Status429TooManyRequests)]
    [ProducesProblem(Status503ServiceUnavailable)]
    public Task<SearchPage> SearchAsync([FromBody] SearchRequest request, CancellationToken cancellationToken) =>
        search.SearchAsync(session.Owner, request, cancellationToken);

    [HttpGet("alternatives", Name = "GetPlaybackAlternatives")]
    [EndpointSummary("Найти доступные подтверждённые замены выбранной публикации")]
    [ProducesResponseType<Track[]>(Status200OK, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesProblem(Status401Unauthorized)]
    [ProducesProblem(Status429TooManyRequests)]
    [ProducesProblem(Status503ServiceUnavailable)]
    public Task<Track[]> GetAlternativesAsync([FromQuery] string trackId, CancellationToken cancellationToken) =>
        search.GetAlternativesAsync(session.Owner, trackId, cancellationToken);
}
