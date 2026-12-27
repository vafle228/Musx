using System.Collections.Concurrent;
using System.Net;

namespace Musx.Api.IntegrationTests.Fakes;

internal sealed class WorkerHandler : HttpMessageHandler
{
    public ConcurrentQueue<RelayPacket> Packets { get; } = new();
    public bool Unavailable { get; set; }
    public TaskCompletionSource? Gate { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var body = await request.Content!.ReadAsByteArrayAsync(token);
        Packets.Enqueue(new RelayPacket(request.Method, request.RequestUri!, request.Headers.Authorization?.ToString(),
            request.Headers.Select(h => h.Key).ToArray(), request.Content.Headers.ContentType?.MediaType,
            request.Content.Headers.Select(h => h.Key).ToArray(), request.Content.Headers.Expires, body));

        // Задержка чтения на стороне Worker не должна задерживать ответ браузеру.
        if (Gate != null)
            await Gate.Task.WaitAsync(TimeSpan.FromSeconds(20));
        if (Unavailable)
            throw new HttpRequestException("Worker остановлен");

        return new HttpResponseMessage(HttpStatusCode.Accepted);
    }
}
