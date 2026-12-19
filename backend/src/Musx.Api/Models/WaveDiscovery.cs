using Musx.Api.Models.Responses;

namespace Musx.Api.Models;

// Ближайшие позиции делят один запрос радио. Если к моменту перехода он не закончен,
// его результат сможет использовать следующее подтверждение в той же волне.
internal sealed class WaveDiscovery
{
    public Track? Direction { get; init; }

    private Lazy<(Track Seed, Task<Track[]> Pool)>? radio;

    public void Start(Track seed, Func<Task<Track[]>> load)
    {
        var candidate = new Lazy<(Track Seed, Task<Track[]> Pool)>(() => (seed, load()));
        var shared = Interlocked.CompareExchange(ref radio, candidate, null) ?? candidate;
        _ = shared.Value;
    }

    public (Track Seed, Task<Track[]> Pool)? Pending => Volatile.Read(ref radio)?.Value;
}
