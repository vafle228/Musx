namespace Musx.Infrastructure.Tests.Fakes;

internal sealed class YandexHttpHandler : HttpMessageHandler
{
    private readonly Queue<HttpResponseMessage> responses;

    public YandexHttpHandler(params HttpResponseMessage[] responses)
    {
        this.responses = new Queue<HttpResponseMessage>(responses);
    }

    public List<HttpRequestMessage> Requests { get; } = [];

    public Action<HttpRequestMessage>? OnRequest { get; init; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        OnRequest?.Invoke(request);
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult(responses.Dequeue());
    }
}
