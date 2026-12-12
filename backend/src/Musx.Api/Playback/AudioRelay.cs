using System.Net;
using System.Net.Http.Headers;
using Musx.Infrastructure.Providers.YouTube;

namespace Musx.Api.Playback;

internal record PreparedAudio(YouTubeAudio Audio, byte[] SeekIndex)
{
    public long SizeBytes => Audio.SizeBytes + SeekIndex.Length;
}

internal sealed class AudioRelay(HttpClient client)
{
    // Ограничиваем запросы к CDN даже для Range: bytes=0-. При перемотке следующий
    // фрагмент читаем сразу с новой позиции, без временного файла и пропуска байтов.
    private const int ChunkSize = 2 * 1024 * 1024;

    // Некоторые декодеры ищут mfra в конце MP4. Без него при дальней перемотке они
    // последовательно открывают сотни фрагментов. Для индекса достаточно начала файла.
    public async Task<PreparedAudio> PrepareAsync(YouTubeAudio audio, CancellationToken cancellationToken)
    {
        const int prefix = 64 * 1024;
        if (audio.Duration < TimeSpan.FromMinutes(15) || audio.SizeBytes < prefix)
            return new(audio, []);

        using var response = await FetchAsync(audio, 0, prefix - 1, cancellationToken);
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        return new(audio, Mp4SeekIndex.Create(bytes, audio.SizeBytes));
    }

    private async Task<HttpResponseMessage> FetchAsync(YouTubeAudio audio, long start, long end, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, audio.Url);
        request.Headers.Range = new RangeHeaderValue(start, end);
        request.Headers.TryAddWithoutValidation("User-Agent", audio.UserAgent);
        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        var headers = response.Content.Headers;
        var range = headers.ContentRange;
        if (response.StatusCode == HttpStatusCode.PartialContent && range?.From == start
            && range.To == end && range.Length == audio.SizeBytes && headers.ContentLength == end - start + 1)
            return response;

        response.Dispose();
        throw new HttpRequestException("Unexpected audio range");
    }

    public async Task<IResult> StreamAsync(HttpContext http, PreparedAudio media, string? range)
    {
        var response = http.Response;
        var size = media.SizeBytes;
        response.Headers.AcceptRanges = "bytes";
        response.Headers.CacheControl = "private, no-store";
        if (!TryRange(range, size, out var start, out var end))
        {
            response.Headers.ContentRange = $"bytes */{size}";
            return PlaybackApi.Error(416, "invalid_range", "Запрошенный диапазон недоступен.");
        }

        void SetHeaders()
        {
            response.ContentType = "audio/mp4";
            response.ContentLength = end - start + 1;
            if (range is null) return;
            response.StatusCode = StatusCodes.Status206PartialContent;
            response.Headers.ContentRange = $"bytes {start}-{end}/{size}";
        }

        if (HttpMethods.IsHead(http.Request.Method))
        {
            SetHeaders();
            return Results.Empty;
        }

        var aborted = http.RequestAborted;
        try
        {
            var audio = media.Audio;
            var lastByte = Math.Min(end, audio.SizeBytes - 1);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(aborted);
            var buffer = new byte[64 * 1024];
            for (var offset = start; offset <= lastByte; offset += ChunkSize)
            {
                var last = Math.Min(lastByte, offset + ChunkSize - 1);
                using var upstream = await FetchAsync(audio, offset, last, aborted);
                if (offset == start) SetHeaders();
                // Ограничиваем ожидание CDN. На паузе сам плеер может долго не читать ответ.
                await using var stream = await upstream.Content.ReadAsStreamAsync(aborted);
                while (true)
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(30));
                    var count = await stream.ReadAsync(buffer, timeout.Token);
                    timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                    if (count == 0) break;
                    await response.Body.WriteAsync(buffer.AsMemory(0, count), aborted);
                }
            }
            if (end >= audio.SizeBytes)
            {
                if (start >= audio.SizeBytes) SetHeaders();
                var first = (int)Math.Max(start - audio.SizeBytes, 0);
                var length = (int)(end - audio.SizeBytes + 1) - first;
                await response.Body.WriteAsync(media.SeekIndex.AsMemory(first, length), aborted);
            }
            return Results.Empty;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
        {
            if (aborted.IsCancellationRequested) return Results.Empty;
            if (response.HasStarted)
            {
                http.Abort();
                return Results.Empty;
            }
            response.Clear();
            return PlaybackApi.Error(503, "media_unavailable", "Не удалось получить фрагмент записи.");
        }
    }

    private static bool TryRange(string? value, long size, out long start, out long end)
    {
        start = 0;
        end = size - 1;
        if (value is null) return true;
        if (!RangeHeaderValue.TryParse(value, out var range) || range.Ranges.Count != 1
            || !range.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase)) return false;

        var part = range.Ranges.Single();
        if (part.From is long from)
        {
            start = from;
            end = Math.Min(end, part.To ?? end);
        }
        else
        {
            start = Math.Max(0, size - part.To!.Value);
        }
        return start <= end;
    }
}
