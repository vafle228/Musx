namespace Musx.Infrastructure.Tests.Recognition.Fakes;

internal sealed class WorkerClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

    public override DateTimeOffset GetUtcNow() => Now;
}
