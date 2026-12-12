using Microsoft.AspNetCore.Mvc;
using Musx.Api.Filters;
using Musx.Api.OpenApi;
using Musx.Api.Services;
using Musx.Infrastructure.Providers.YouTube;
using static Microsoft.AspNetCore.Http.StatusCodes;

namespace Musx.Api.Controllers;

[ApiController]
[Tags("Playback")]
[ServiceFilter<PlayerSession>]
public sealed class PrefixController : ControllerBase
{
    private readonly PlayerSession session;
    private readonly PrefixCache prefixes;
    private readonly YouTubeAudioClient audioClient;

    public PrefixController(PlayerSession session, PrefixCache prefixes, YouTubeAudioClient audioClient)
    {
        this.session = session;
        this.prefixes = prefixes;
        this.audioClient = audioClient;
    }

    [HttpPost("preparations/{preparationId}/prefix", Name = "PreloadPrefix")]
    [EndpointSummary("Сохранить в памяти сервера до 256 КиБ начала записи для предзагрузки")]
    [ProducesResponseType(Status204NoContent)]
    [ProducesProblem(Status400BadRequest)]
    [ProducesProblem(Status401Unauthorized)]
    [ProducesProblem(Status404NotFound)]
    [ProducesProblem(Status409Conflict)]
    [ProducesProblem(Status410Gone)]
    [ProducesProblem(Status503ServiceUnavailable)]
    public async Task<IActionResult> PreloadPrefixAsync([FromRoute] string preparationId, CancellationToken cancellationToken)
    {
        await prefixes.WarmAsync(session.Owner, preparationId, audioClient, cancellationToken);

        return NoContent();
    }
}
