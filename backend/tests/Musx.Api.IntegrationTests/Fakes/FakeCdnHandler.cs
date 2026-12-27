using System.Net;
using System.Net.Http.Headers;
using Musx.Tests.Fixtures;

namespace Musx.Api.IntegrationTests.Fakes;

public sealed class FakeCdnHandler : HttpMessageHandler
{
    // Полный GET песни должен пересечь границу фрагмента в 2 МиБ.
    public const int SongSize = 2 * 1024 * 1024 + 33;

    public int SizeBytes => LongMix ? Mp4Fixture.Length : SongSize;
    public bool LongMix { get; set; }
    public bool IgnoreRange { get; set; }
    public int? TruncateOnRequest { get; set; }
    public Action? OnRequest { get; set; }
    public TaskCompletionSource<CancellationToken>? PendingDownload { get; set; }
    public int RequestCount { get; private set; }
    public bool ReceivedAuthorization { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        RequestCount++;
        OnRequest?.Invoke();
        if (PendingDownload != null)
        {
            PendingDownload.TrySetResult(cancellationToken);
            return WaitForCancellationAsync(cancellationToken);
        }

        ReceivedAuthorization |= request.Headers.Authorization is not null;

        if (IgnoreRange)
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));

        var range = request.Headers.Range!.Ranges.Single();
        var start = (int)range.From!.Value;
        var end = (int)range.To!.Value;
        var content = new ByteArrayContent(TruncateOnRequest == RequestCount ? [] : CreateBytes(start, end));
        content.Headers.ContentLength = end - start + 1;
        content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, SizeBytes);

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content });
    }

    private static async Task<HttpResponseMessage> WaitForCancellationAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        throw new InvalidOperationException();
    }

    private byte[] CreateBytes(int start, int end)
    {
        var data = new byte[end - start + 1];
        for (var i = 0; i < data.Length; i++)
            data[i] = (byte)(start + i);

        if (LongMix)
        {
            var prefix = Mp4Fixture.Prefix();
            if (start < prefix.Length)
                prefix.AsSpan(start, Math.Min(data.Length, prefix.Length - start)).CopyTo(data);
        }

        return data;
    }
}
