using Microsoft.AspNetCore.Mvc;
using Musx.Api.Extensions;
using Musx.Api.OpenApi;
using Musx.Api.Services;
using Musx.Infrastructure.Providers;
using static Microsoft.AspNetCore.Http.StatusCodes;

namespace Musx.Api.Controllers;

[ApiController]
[Route("media/review")]
[Tags("Administration")]
public sealed class ReviewMediaController : ControllerBase
{
    private readonly ReviewPlayback playback;
    private readonly AudioStreamClient audio;

    public ReviewMediaController(ReviewPlayback playback, AudioStreamClient audio)
    {
        this.playback = playback;
        this.audio = audio;
    }

    [HttpHead("{mediaId}", Name = "HeadReviewMedia")]
    [EndpointSummary("Проверить служебный билет и получить размер аудио")]
    [ProducesResponseType(Status200OK)]
    [ProducesResponseType(Status206PartialContent)]
    [ProducesResponseType(typeof(void), Status401Unauthorized)]
    [ProducesResponseType(typeof(void), Status416RangeNotSatisfiable)]
    public async Task HeadAsync(
        [FromRoute] string mediaId,
        [FromQuery] string? ticket,
        [FromHeader(Name = "Range")] string? range,
        CancellationToken cancellationToken)
    {
        var review = await playback.OpenAsync(mediaId, ticket, cancellationToken);
        var prepared = review.Media.Prepared;
        Response.SetMediaHeaders(range, prepared.SizeBytes, prepared.Audio.ContentType);
    }

    [HttpGet("{mediaId}", Name = "GetReviewMedia")]
    [EndpointSummary("Слушать публикацию для разметки, пока действуют права и сеанс")]
    [ProducesResponseType<Stream>(Status200OK, "audio/mp4", "audio/mpeg")]
    [ProducesResponseType<Stream>(Status206PartialContent, "audio/mp4", "audio/mpeg")]
    [ProducesProblem(Status401Unauthorized)]
    [ProducesProblem(Status416RangeNotSatisfiable)]
    [ProducesProblem(Status503ServiceUnavailable)]
    public async Task GetAsync(
        [FromRoute] string mediaId,
        [FromQuery] string? ticket,
        [FromHeader(Name = "Range")] string? range,
        CancellationToken cancellationToken)
    {
        var review = await playback.OpenAsync(mediaId, ticket, cancellationToken);
        var prepared = review.Media.Prepared;
        var bytes = Response.SetMediaHeaders(range, prepared.SizeBytes, prepared.Audio.ContentType);

        using var finished = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var revoked = CancellationTokenSource.CreateLinkedTokenSource(review.Media.Disconnected);
        using var registration = revoked.Token.Register(HttpContext.Abort);
        var monitor = playback.MonitorAsync(review, revoked, finished.Token);
        try
        {
            await audio.CopyToAsync(prepared, bytes.Start, bytes.End, Response.Body, cancellationToken);
        }
        finally
        {
            await finished.CancelAsync();
            await monitor;
        }
    }
}
