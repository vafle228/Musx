using Musx.Infrastructure.Providers.Yandex.Models;

namespace Musx.Api.Models;

internal sealed class PendingConnection(string sessionHash, YandexChallenge challenge, DateTimeOffset now)
{
    public Guid Id { get; } = Guid.NewGuid();
    public string SessionHash { get; } = sessionHash;
    public YandexChallenge Challenge { get; } = challenge;
    public DateTimeOffset ExpiresAt { get; } = now.AddSeconds(challenge.ExpiresInSeconds);
    public DateTimeOffset NextPoll { get; set; } = now.AddSeconds(challenge.IntervalSeconds);
    public bool Polling { get; set; }
}
