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
    private const int PreloadBytes = 512 * 1024;
    private const int MetadataBytes = 128 * 1024;
    private static readonly TimeSpan PreloadTimeout = TimeSpan.FromSeconds(55);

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
        [FromQuery] bool preload,
        [FromHeader(Name = "Range")] string? range,
        CancellationToken cancellationToken)
    {
        var reservation = store.Open(mediaId, ticket);
        var media = reservation.Audio;
        var bytes = SetResponseHeaders(range, media.SizeBytes);
        var start = bytes.Start;

        // Для длинного MP4 браузер может отдельно запросить индекс в конце файла.
        // При открытом Range после префикса не держим соединение с CDN в ожидании перехода.
        if (preload && !reservation.State.Active && bytes.End >= PreloadBytes
            && start < media.SizeBytes - MetadataBytes)
        {
            if (start < PreloadBytes)
            {
                await audioClient.CopyToAsync(media, start, PreloadBytes - 1, Response.Body, cancellationToken);
                await Response.Body.FlushAsync(cancellationToken);
                start = PreloadBytes;
            }

            await WaitForActivationAsync(reservation, cancellationToken);
        }

        await audioClient.CopyToAsync(media, start, bytes.End, Response.Body, cancellationToken);
    }

    private static async Task WaitForActivationAsync(Reservation reservation, CancellationToken cancellationToken)
    {
        try
        {
            if (!await reservation.Activation.Task.WaitAsync(PreloadTimeout, cancellationToken))
                throw new ApiException(ApiErrors.InvalidTicket);
        }
        catch (TimeoutException exception)
        {
            throw new ApiException(ApiErrors.InvalidTicket, exception);
        }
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
        SetResponseHeaders(range, media.Audio.SizeBytes);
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
