namespace Musx.Api.IntegrationTests.Fakes;

public sealed class WorkerProbeClock : TimeProvider
{
    private readonly TaskCompletionSource checkedTwice = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool observing;
    private int checks;

    public Task WaitForTwoChecksAsync(CancellationToken token)
    {
        // Перед каждой попыткой взять задание Worker проверяет срок действия пульса.
        // Второе чтение подтверждает, что первый проход цикла уже завершён.
        observing = true;
        return checkedTwice.Task.WaitAsync(token);
    }

    public override DateTimeOffset GetUtcNow()
    {
        if (observing && Interlocked.Increment(ref checks) == 2)
            checkedTwice.TrySetResult();

        return DateTimeOffset.UnixEpoch;
    }
}
