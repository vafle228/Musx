namespace Musx.Infrastructure.Tests.Fakes;

internal sealed class YandexHttpHandler : HttpMessageHandler
{
    private readonly Queue<HttpResponseMessage> responses;

    public YandexHttpHandler(params HttpResponseMessage[] responses)
    {
        this.responses = new Queue<HttpResponseMessage>(responses);
    }

    public List<HttpRequestMessage> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Requests.Add(request);

        return Task.FromResult(responses.Dequeue());
    }
}
