using Musx.Api.Models.Responses;

namespace Musx.Api.Models;

// Ближайшие позиции делят один запрос радио. Если к моменту перехода он не закончен,
// его результат сможет использовать следующее подтверждение в той же волне.
internal sealed class WaveDiscovery
{
    private Lazy<Task<Track[]>>? radio;

    public void Start(Func<Task<Track[]>> load)
    {
        var candidate = new Lazy<Task<Track[]>>(load);
        var shared = Interlocked.CompareExchange(ref radio, candidate, null) ?? candidate;
        _ = shared.Value;
    }

    public Track[]? Ready
    {
        get
        {
            var shared = Volatile.Read(ref radio);

            return shared is { IsValueCreated: true } && shared.Value.IsCompletedSuccessfully ? shared.Value.Result : null;
        }
    }
}
