using System.Net.Mime;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Musx.Api.Filters;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Api.OpenApi;
using Musx.Api.Services;
using static Microsoft.AspNetCore.Http.StatusCodes;

namespace Musx.Api.Controllers;

[ApiController]
[Route("settings")]
[Tags("Profile")]
[ServiceFilter<PlayerSession>]
public sealed class SettingsController : ControllerBase
{
    private readonly PlayerSession session;
    private readonly WaveSettingsService settings;

    public SettingsController(PlayerSession session, WaveSettingsService settings)
    {
        this.session = session;
        this.settings = settings;
    }

    [HttpPatch(Name = "UpdateSettings")]
    [EndpointSummary("Изменить режим волны и обновить будущие рекомендации")]
    [ProducesResponseType<WaveSettings>(Status200OK, MediaTypeNames.Application.Json)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesProblem(Status401Unauthorized)]
    [ProducesProblem(Status409Conflict)]
    public Task<WaveSettings> UpdateAsync(
        [FromQuery, BindRequired] long revision, [FromBody] SettingsPatch request, CancellationToken cancellationToken) =>
        settings.UpdateAsync(session.Owner, revision, request, cancellationToken);
}
