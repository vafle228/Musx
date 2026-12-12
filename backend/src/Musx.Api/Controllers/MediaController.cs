using Microsoft.AspNetCore.Mvc;
using Musx.Api.Exceptions;
using Musx.Api.Models;
using Musx.Api.OpenApi;
using Musx.Api.Services;
using Musx.Infrastructure.Providers;
using static Microsoft.AspNetCore.Http.StatusCodes;

namespace Musx.Api.Controllers;

[ApiController]
[Route("media")]
[Tags("Playback")]
public sealed class MediaController : ControllerBase
{
    private const string Mp4 = "audio/mp4";
    private const string Mp3 = "audio/mpeg";
    private const int DefaultPrefixKiB = 512;
    private const int EconomyPrefixKiB = 160;
    private const int SecondaryPrefixKiB = 256;
    private const int MetadataBytes = 128 * 1024;

    private readonly PlaybackStore store;
    private readonly AudioStreamClient audioClient;
    private readonly PrefixCache prefixes;
    private readonly TimeProvider clock;

    public MediaController(PlaybackStore store, AudioStreamClient audioClient, PrefixCache prefixes, TimeProvider clock)
    {
        this.store = store;
        this.audioClient = audioClient;
        this.prefixes = prefixes;
        this.clock = clock;
    }

    [HttpGet("{mediaId}", Name = "GetMedia")]
    [EndpointSummary("Прочитать звук целиком или по диапазону байтов")]
    [ProducesResponseType<Stream>(Status200OK, Mp4, Mp3)]
    [ProducesResponseType<Stream>(Status206PartialContent, Mp4, Mp3)]
    [ProducesProblem(Status401Unauthorized)]
    [ProducesProblem(Status416RangeNotSatisfiable)]
    [ProducesProblem(Status503ServiceUnavailable)]
    public async Task GetMediaAsync(
        [FromRoute] string mediaId,
        [FromQuery] string? ticket,
        [FromQuery] bool preload,
        [FromQuery] int? prefixKiB,
        [FromHeader(Name = "Range")] string? range,
        CancellationToken cancellationToken)
    {
        var reservation = store.Open(mediaId, ticket);
        using var registration = reservation.Disconnected.Register(HttpContext.Abort);
        var media = reservation.Audio;
        var bytes = SetResponseHeaders(range, media.SizeBytes, media.Audio.ContentType);
        var start = bytes.Start;
        var limit = (prefixKiB is EconomyPrefixKiB or SecondaryPrefixKiB ? prefixKiB.Value : DefaultPrefixKiB) * 1024;

        // Для длинного MP4 браузер может отдельно запросить индекс в конце файла.
        // При открытом Range после префикса не держим соединение с CDN в ожидании перехода.
        if (preload && !reservation.State.Active && bytes.End >= limit && start < media.SizeBytes - MetadataBytes)
        {
            if (start < limit)
            {
                await CopyRangeAsync(reservation, start, limit - 1, cancellationToken);
                await Response.Body.FlushAsync(cancellationToken);
                start = limit;
            }

            await WaitForActivationAsync(reservation, cancellationToken);
        }

        await CopyRangeAsync(reservation, start, bytes.End, cancellationToken);
    }

    private async Task CopyRangeAsync(Reservation reservation, long start, long end, CancellationToken cancellationToken)
    {
        var prefix = prefixes.Get(reservation.Preparation.PreparationId, start, end);
        if (!prefix.IsEmpty)
        {
            await Response.Body.WriteAsync(prefix, cancellationToken);
            start += prefix.Length;
        }

        if (start <= end)
            await audioClient.CopyToAsync(reservation.Audio, start, end, Response.Body, cancellationToken);
    }

    private async Task WaitForActivationAsync(Reservation reservation, CancellationToken cancellationToken)
    {
        try
        {
            var remaining = reservation.State.ExpiresAt - clock.GetUtcNow();
            if (remaining <= TimeSpan.Zero || !await reservation.Activation.Task.WaitAsync(remaining, clock, cancellationToken))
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
        var media = store.Open(mediaId, ticket).Audio;
        SetResponseHeaders(range, media.SizeBytes, media.Audio.ContentType);
    }

    private AudioRange SetResponseHeaders(string? range, long size, string contentType)
    {
        Response.Headers.AcceptRanges = "bytes";
        Response.Headers.CacheControl = "private, no-store";

        if (AudioRange.Parse(range, size) is not { } bytes)
        {
            Response.Headers.ContentRange = $"bytes */{size}";
            throw new ApiException(ApiErrors.InvalidRange);
        }

        Response.ContentType = contentType;
        Response.ContentLength = bytes.Length;

        if (range is not null)
        {
            Response.StatusCode = Status206PartialContent;
            Response.Headers.ContentRange = $"bytes {bytes.Start}-{bytes.End}/{size}";
        }

        return bytes;
    }
}
