using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Musx.Api.Exceptions;
using Musx.Api.Models;
using Musx.Api.Models.Responses;
using Musx.Api.Settings;
using Musx.Infrastructure.Providers.Yandex.Interfaces;

namespace Musx.Api.Services;

public sealed class YandexConnections
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    private readonly Lock gate = new();
    private readonly IYandexAuthorization authorization;
    private readonly IMemoryCache cache;
    private readonly TimeProvider clock;
    private readonly bool enabled;
    internal Guid HostId { get; } = Guid.NewGuid();

    public YandexConnections(
        IYandexAuthorization authorization, IMemoryCache cache, TimeProvider clock, IOptions<YandexSettings> settings)
    {
        this.authorization = authorization;
        this.cache = cache;
        this.clock = clock;
        enabled = settings.Value.Enabled;
    }

    internal YandexSession? Find(PlaybackOwner owner) =>
        owner.Guest ? null : cache.Get<YandexSession>((typeof(YandexSession), owner.Id));

    internal YandexSession Require(PlaybackOwner owner) =>
        Find(owner) ?? throw new ApiException(ApiErrors.YandexNotConnected);

    public YandexConnection Status(Guid userId) => new(enabled, Find(new PlaybackOwner(userId)) is not null);

    public async Task<DeviceLogin> StartAsync(Guid userId, string sessionHash, CancellationToken cancellationToken)
    {
        if (!enabled)
            throw new ApiException(ApiErrors.YandexUnavailable);

        var start = Guid.NewGuid();
        var key = (typeof(DeviceLogin), userId);
        lock (gate)
        {
            if (cache.TryGetValue(key, out _) || Find(new PlaybackOwner(userId)) is not null)
                throw new ApiException(ApiErrors.RateLimited);

            cache.Remove((typeof(PendingConnection), userId));
            cache.Set(key, start, TimeSpan.FromMinutes(1));
        }

        try
        {
            var challenge = await authorization.StartAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var pending = new PendingConnection(sessionHash, challenge, clock.GetUtcNow());
            lock (gate)
            {
                // При отключении во время запроса новый код не должен вернуть доступ.
                if (cache.Get<Guid>(key) != start)
                    throw new ApiException(ApiErrors.ConnectionExpired);

                cache.Set((typeof(PendingConnection), userId), pending, pending.ExpiresAt);
            }

            return new DeviceLogin(pending.Id, challenge.UserCode, challenge.VerificationUrl,
                challenge.IntervalSeconds, challenge.ExpiresInSeconds);
        }
        finally
        {
            lock (gate)
            {
                if (cache.Get<Guid>(key) == start)
                    cache.Set(key, Guid.Empty, RetryDelay);
            }
        }
    }

    public async Task<YandexConnection> ConfirmAsync(
        Guid userId, string sessionHash, Guid id, CancellationToken cancellationToken)
    {
        var key = (typeof(PendingConnection), userId);
        PendingConnection pending;
        lock (gate)
        {
            // Только исходное устройство обменивает код и не чаще интервала Яндекса.
            pending = cache.Get<PendingConnection>(key) ?? throw new ApiException(ApiErrors.ConnectionExpired);
            var now = clock.GetUtcNow();
            if (pending.Id != id || pending.SessionHash != sessionHash || pending.ExpiresAt <= now)
                throw new ApiException(ApiErrors.ConnectionExpired);

            if (pending.Polling || pending.NextPoll > now)
                return new YandexConnection(enabled, false);

            pending.Polling = true;
            pending.NextPoll = now.AddSeconds(pending.Challenge.IntervalSeconds);
        }

        try
        {
            var access = await authorization.PollAsync(pending.Challenge.DeviceCode, cancellationToken);
            lock (gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (cache.Get<PendingConnection>(key) != pending || pending.ExpiresAt <= clock.GetUtcNow())
                    throw new ApiException(ApiErrors.ConnectionExpired);

                if (access is null)
                    return new YandexConnection(enabled, false);

                cache.Remove(key);
                var session = new YandexSession(id, access.Client);
                var options = new MemoryCacheEntryOptions()
                    .SetAbsoluteExpiration(access.Lifetime)
                    .AddExpirationToken(new CancellationChangeToken(session.Disconnected))
                    .RegisterPostEvictionCallback(static (_, value, _, _) => ((YandexSession)value!).Disconnect());
                cache.Set((typeof(YandexSession), userId), session, options);
            }

            return new YandexConnection(enabled, true);
        }
        finally
        {
            lock (gate)
                pending.Polling = false;
        }
    }

    internal bool Disconnect(Guid userId, Guid? connectionId)
    {
        YandexSession? session;
        lock (gate)
        {
            // Отмена может прийти после выдачи токена или после нового входа с другого устройства.
            session = Find(new PlaybackOwner(userId));
            if (connectionId is not null && connectionId != session?.Id
                && connectionId != cache.Get<PendingConnection>((typeof(PendingConnection), userId))?.Id)
                return false;

            cache.Remove((typeof(DeviceLogin), userId));
            cache.Remove((typeof(PendingConnection), userId));
            cache.Remove((typeof(YandexSession), userId));
        }

        session?.Disconnect();

        return session is not null;
    }
}
