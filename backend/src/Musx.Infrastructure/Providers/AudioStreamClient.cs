using System.Net;
using System.Net.Http.Headers;
using Musx.Infrastructure.Providers.Exceptions;
using Musx.Infrastructure.Providers.Models;
using Musx.Infrastructure.Providers.YouTube;

namespace Musx.Infrastructure.Providers;

public sealed class AudioStreamClient
{
    public const string ClientName = "AudioStream";

    private const int PrefixSize = 64 * 1024;
    private const int BufferSize = 64 * 1024;
    private const int ChunkSize = 2 * 1024 * 1024;

    private static readonly TimeSpan MinimumIndexedDuration = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(30);

    private readonly HttpClient client;

    public AudioStreamClient(HttpClient client)
    {
        this.client = client;
    }

    public async Task<PreparedAudio> PrepareAsync(AudioStream audio, CancellationToken cancellationToken)
    {
        if (audio.ContentType != "audio/mp4" || audio.Duration < MinimumIndexedDuration || audio.SizeBytes < PrefixSize)
            return new PreparedAudio(audio, []);

        try
        {
            using var response = await FetchAsync(audio, 0, PrefixSize - 1, cancellationToken);
            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            if (bytes.Length != PrefixSize)
                throw new EndOfStreamException(MediaErrorMessages.TruncatedRange);

            var index = Mp4SeekIndex.Create(bytes, audio.SizeBytes);

            return new PreparedAudio(audio, index);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            throw new MediaException(MediaErrorMessages.PrefixUnavailable, exception);
        }
    }

    public async Task CopyToAsync(
        PreparedAudio media,
        long start,
        long end,
        Stream destination,
        CancellationToken cancellationToken,
        Action<long, ReadOnlyMemory<byte>>? observe = null)
    {
        try
        {
            var audioSize = media.Audio.SizeBytes;
            if (start < audioSize)
                await CopyAudioAsync(media.Audio, start, Math.Min(end, audioSize - 1), destination, cancellationToken, observe);

            if (end >= audioSize)
            {
                var first = (int)Math.Max(start - audioSize, 0);
                var length = (int)(end - audioSize + 1) - first;

                await destination.WriteAsync(media.SeekIndex.AsMemory(first, length), cancellationToken);
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
                                          && exception is HttpRequestException or IOException or OperationCanceledException)
        {
            throw new MediaException(MediaErrorMessages.FragmentUnavailable, exception);
        }
    }

    private async Task CopyAudioAsync(
        AudioStream audio,
        long start,
        long end,
        Stream destination,
        CancellationToken cancellationToken,
        Action<long, ReadOnlyMemory<byte>>? observe)
    {
        var buffer = new byte[BufferSize];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        // Даже для открытого диапазона при перемотке хватит нового запроса к CDN с нужного байта.
        for (var offset = start; offset <= end;)
        {
            var last = offset + Math.Min(end - offset, ChunkSize - 1);
            using var response = await FetchAsync(audio, offset, last, cancellationToken);
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);

            await CopyChunkAsync(stream, destination, offset, last - offset + 1, buffer, timeout, cancellationToken, observe);
            offset = last + 1;
        }
    }

    private static async Task CopyChunkAsync(
        Stream source,
        Stream destination,
        long offset,
        long remaining,
        byte[] buffer,
        CancellationTokenSource timeout,
        CancellationToken cancellationToken,
        Action<long, ReadOnlyMemory<byte>>? observe)
    {
        while (remaining > 0)
        {
            // На паузе плеер может долго не читать ответ. Ограничиваем только ожидание CDN.
            timeout.CancelAfter(ReadTimeout);
            var count = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length)), timeout.Token);
            timeout.CancelAfter(Timeout.InfiniteTimeSpan);

            if (count == 0)
                throw new EndOfStreamException(MediaErrorMessages.TruncatedRange);

            await destination.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
            observe?.Invoke(offset, buffer.AsMemory(0, count));
            offset += count;
            remaining -= count;
        }
    }

    private async Task<HttpResponseMessage> FetchAsync(
        AudioStream audio,
        long start,
        long end,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, audio.Url);
        request.Headers.Range = new RangeHeaderValue(start, end);
        request.Headers.TryAddWithoutValidation("User-Agent", audio.UserAgent);

        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        var headers = response.Content.Headers;
        var range = headers.ContentRange;

        if (response.StatusCode == HttpStatusCode.PartialContent
            && range?.From == start
            && range.To == end
            && range.Length == audio.SizeBytes
            && headers.ContentLength == end - start + 1)
            return response;

        response.Dispose();
        throw new HttpRequestException(MediaErrorMessages.UnexpectedRange);
    }
}
