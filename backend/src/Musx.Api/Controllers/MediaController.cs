using Microsoft.AspNetCore.Mvc;
using Musx.Api.Exceptions;
using Musx.Api.Models;
using Musx.Api.OpenApi;
using Musx.Api.Services;
using Musx.Infrastructure.Providers.YouTube;
using static Microsoft.AspNetCore.Http.StatusCodes;

namespace Musx.Api.Controllers;

[ApiController]
[Route("media")]
[Tags("Playback")]
public sealed class MediaController : ControllerBase
{
    private const string AudioContentType = "audio/mp4";

    private readonly PlaybackStore store;
    private readonly YouTubeAudioClient audioClient;

    public MediaController(PlaybackStore store, YouTubeAudioClient audioClient)
    {
        this.store = store;
        this.audioClient = audioClient;
    }

    [HttpGet("{mediaId}", Name = "GetMedia")]
    [EndpointSummary("Прочитать звук целиком или по диапазону байтов")]
    [ProducesResponseType<Stream>(Status200OK, AudioContentType)]
    [ProducesResponseType<Stream>(Status206PartialContent, AudioContentType)]
    [ProducesProblem(Status401Unauthorized)]
    [ProducesProblem(Status416RangeNotSatisfiable)]
    [ProducesProblem(Status503ServiceUnavailable)]
    public async Task GetMediaAsync(
        [FromRoute] string mediaId,
        [FromQuery] string? ticket,
        [FromHeader(Name = "Range")] string? range,
        CancellationToken cancellationToken)
    {
        var media = store.Open(mediaId, ticket);
        var bytes = SetResponseHeaders(range, media.SizeBytes);

        await audioClient.CopyToAsync(media, bytes.Start, bytes.End, Response.Body, cancellationToken);
    }

    [HttpHead("{mediaId}", Name = "HeadMedia")]
    [EndpointSummary("Получить размер и тип аудио без тела ответа")]
    [ProducesResponseType(Status200OK)]
    [ProducesResponseType(Status206PartialContent)]
    [ProducesResponseType(typeof(void), Status401Unauthorized)]
    [ProducesResponseType(typeof(void), Status416RangeNotSatisfiable)]
    public void HeadMedia(
        [FromRoute] string mediaId,
        [FromQuery] string? ticket,
        [FromHeader(Name = "Range")] string? range)
    {
        var media = store.Open(mediaId, ticket);
        SetResponseHeaders(range, media.SizeBytes);
    }

    private AudioRange SetResponseHeaders(string? range, long size)
    {
        Response.Headers.AcceptRanges = "bytes";
        Response.Headers.CacheControl = "private, no-store";

        if (AudioRange.Parse(range, size) is not { } bytes)
        {
            Response.Headers.ContentRange = $"bytes */{size}";
            throw new ApiException(ApiErrors.InvalidRange);
        }

        Response.ContentType = AudioContentType;
        Response.ContentLength = bytes.Length;

        if (range is not null)
        {
            Response.StatusCode = Status206PartialContent;
            Response.Headers.ContentRange = $"bytes {bytes.Start}-{bytes.End}/{size}";
        }

        return bytes;
    }
}
