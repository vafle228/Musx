namespace Musx.Api.IntegrationTests.Fakes;

public sealed class CdnReadGate : DelegatingHandler
{
    private readonly TaskCompletionSource blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int remaining;

    public void BlockNext(int count) => Interlocked.Exchange(ref remaining, count);

    public Task WaitUntilBlockedAsync() => blocked.Task.WaitAsync(TimeSpan.FromSeconds(5));

    public void Release() => release.TrySetResult();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var left = Interlocked.Decrement(ref remaining);
        if (left >= 0)
        {
            if (left == 0)
                blocked.TrySetResult();

            await release.Task.WaitAsync(cancellationToken);
        }

        return await base.SendAsync(request, cancellationToken);
    }
}
