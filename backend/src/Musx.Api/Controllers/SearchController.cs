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

    public SearchController(SearchService search)
    {
        this.search = search;
    }

    [HttpPost(Name = "Search")]
    [Consumes(MediaTypeNames.Application.Json)]
    [EndpointSummary("Найти музыку на YouTube по тексту или открыть запись по ссылке")]
    [ProducesResponseType<SearchPage>(Status200OK, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesProblem(Status401Unauthorized)]
    [ProducesProblem(Status422UnprocessableEntity)]
    [ProducesProblem(Status429TooManyRequests)]
    [ProducesProblem(Status503ServiceUnavailable)]
    public Task<SearchPage> SearchAsync([FromBody] SearchRequest request, CancellationToken cancellationToken) =>
        search.SearchAsync(request, cancellationToken);
}
