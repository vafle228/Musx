using Microsoft.Extensions.Options;
using Musx.Infrastructure.Persistence.Recognition;

namespace Musx.Worker;

public sealed class WorkerState
{
    private readonly TimeProvider clock;
    private readonly double loadLimit;
    private long processed;
    private long lastCount;
    private DateTimeOffset since;
    private int speed;
    private long heartbeat;
    private volatile bool paused;

    public WorkerState(TimeProvider clock, IOptions<RecognitionSettings> options)
    {
        this.clock = clock;
        loadLimit = options.Value.LoadLimit;
        since = clock.GetUtcNow();
    }

    public bool Healthy => clock.GetUtcNow().Ticks - Interlocked.Read(ref heartbeat) < TimeSpan.FromSeconds(15).Ticks;
    public bool Paused => paused;

    public void Completed() => Interlocked.Increment(ref processed);

    public void Pulse() => Interlocked.Exchange(ref heartbeat, clock.GetUtcNow().Ticks);

    public int Sample(double load)
    {
        paused = load >= loadLimit;
        var now = clock.GetUtcNow();
        if (now - since >= TimeSpan.FromMinutes(1))
        {
            var count = Interlocked.Read(ref processed);
            speed = (int)((count - lastCount) / (now - since).TotalMinutes);
            lastCount = count;
            since = now;
        }

        return speed;
    }
}
