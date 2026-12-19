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

    private readonly PlaybackTickets tickets;
    private readonly AudioStreamClient audioClient;
    private readonly PrefixCache prefixes;
    private readonly TimeProvider clock;

    public MediaController(PlaybackTickets tickets, AudioStreamClient audioClient, PrefixCache prefixes, TimeProvider clock)
    {
        this.tickets = tickets;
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
        var access = tickets.Open(mediaId, ticket);
        using var registration = access.Disconnected.Register(HttpContext.Abort);
        var media = access.Prepared;
        var bytes = SetResponseHeaders(range, media.SizeBytes, media.Audio.ContentType);
        var start = bytes.Start;
        var limit = (prefixKiB is EconomyPrefixKiB or SecondaryPrefixKiB ? prefixKiB.Value : DefaultPrefixKiB) * 1024;

        // Для длинного MP4 браузер может отдельно запросить индекс в конце файла.
        // При открытом Range после префикса не держим соединение с CDN в ожидании перехода.
        if (preload && access is Reservation { State.Active: false } reservation
            && bytes.End >= limit && start < media.SizeBytes - MetadataBytes)
        {
            if (start < limit)
            {
                await CopyRangeAsync(reservation, start, limit - 1, cancellationToken);
                await Response.Body.FlushAsync(cancellationToken);
                start = limit;
            }

            await WaitForActivationAsync(reservation, cancellationToken);
        }

        await CopyRangeAsync(access, start, bytes.End, cancellationToken);
    }

    private async Task CopyRangeAsync(MediaTicket access, long start, long end, CancellationToken cancellationToken)
    {
        var prefix = prefixes.Get(access.Id, start, end);
        if (!prefix.IsEmpty)
        {
            await Response.Body.WriteAsync(prefix, cancellationToken);
            start += prefix.Length;
        }

        if (start <= end)
            await audioClient.CopyToAsync(access.Prepared, start, end, Response.Body, cancellationToken);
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
        var media = tickets.Open(mediaId, ticket).Prepared;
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
