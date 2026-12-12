using Microsoft.Extensions.Caching.Memory;
using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Api.Models;
using Musx.Api.Models.Responses;
using Musx.Core.Exceptions;

namespace Musx.Api.Services;

// Подтверждённая очередь общая для устройств одного аккаунта в пределах процесса API.
public sealed class PlaybackStore
{
    private static readonly TimeSpan QueueLifetime = TimeSpan.FromDays(1);

    private readonly IMemoryCache cache;
    private readonly TimeProvider clock;
    private readonly YandexConnections connections;

    // Сериализуем изменения одной очереди, включая запись реакции в PostgreSQL.
    // Число семафоров ограничено независимо от числа гостевых сеансов. YouTube вызываем до входа.
    private readonly SemaphoreSlim[] gates = Enumerable.Range(0, 256).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    public PlaybackStore(IMemoryCache cache, TimeProvider clock, YandexConnections connections)
    {
        this.cache = cache;
        this.clock = clock;
        this.connections = connections;
    }

    internal PlaybackSession GetSession(PlaybackOwner owner, long? revision = null)
    {
        var session = cache.Get<PlaybackSession>(owner) ?? PlaybackSession.Empty;
        if (revision is not null && session.Queue.Revision != revision)
            throw new PlaybackException(PlaybackErrorCode.QueueChanged);

        return WithoutDisconnectedSources(owner, session);
    }

    public async Task DisconnectYandexAsync(Guid userId)
    {
        var owner = new PlaybackOwner(userId);
        var gate = Gate(owner);
        await gate.WaitAsync();
        try
        {
            // Отзываем билеты и меняем версию вместе, чтобы старый план не вернул треки при повторном входе.
            if (!connections.Disconnect(userId))
                return;

            var session = GetSession(owner);
            var queue = session.Queue with { Revision = session.Queue.Revision + 1 };
            cache.Set(owner, session with { Queue = queue, Discovery = null }, QueueLifetime);
        }
        finally
        {
            gate.Release();
        }
    }

    private PlaybackSession WithoutDisconnectedSources(PlaybackOwner owner, PlaybackSession session)
    {
        if (owner.Guest || connections.Find(owner) is not null)
            return session;

        var queue = session.Queue;
        if (!queue.Upcoming.Any(IsYandex) && !IsYandex(queue.Previous) && !IsYandex(queue.Current)
            && !session.Pool.Any(track => TrackFactory.IsYandex(track.TrackId))
            && !session.Alternatives.Any(track => TrackFactory.IsYandex(track.TrackId)))
            return session;

        return session with
        {
            Queue = queue with
            {
                Current = IsYandex(queue.Current) ? null : queue.Current,
                Previous = IsYandex(queue.Previous) ? null : queue.Previous,
                Upcoming = queue.Upcoming.Where(entry => !IsYandex(entry)).ToArray()
            },
            Pool = session.Pool.Where(track => !TrackFactory.IsYandex(track.TrackId)).ToArray(),
            Alternatives = session.Alternatives.Where(track => !TrackFactory.IsYandex(track.TrackId)).ToArray(),
            Discovery = null
        };
    }

    private static bool IsYandex(Entry? entry) => entry is not null && TrackFactory.IsYandex(entry.Track.TrackId);

    public PlaybackQueue GetQueue(PlaybackOwner owner) => GetSession(owner).Queue;

    public Track? GetActivatedTrack(Guid userId, string trackId) => cache.Get<Track>((userId, trackId));

    internal void Save(Reservation item)
    {
        // Ещё минуту отличаем истёкшую подготовку от неизвестной. Доступ к звуку проверяется отдельно.
        cache.Set(item.Preparation.PreparationId, item, item.State.ExpiresAt.AddMinutes(1));
    }

    public async Task CancelAsync(PlaybackOwner owner, string id, CancellationToken cancellationToken)
    {
        var gate = Gate(owner);
        await gate.WaitAsync(cancellationToken);
        try
        {
            var item = GetPending(owner, id);

            cache.Remove(id);
            item.Activation.TrySetResult(false);
        }
        finally
        {
            gate.Release();
        }
    }

    internal Reservation GetPendingPreload(PlaybackOwner owner, string id)
    {
        var item = GetPending(owner, id);

        return item.Preload is null ? throw new ApiException(ApiErrors.InvalidRequest) : item;
    }

    internal Reservation GetPending(PlaybackOwner owner, string id)
    {
        var item = GetReservation(owner, id);
        item.State.EnsurePending(clock.GetUtcNow());

        return item;
    }

    internal Task<PlaybackQueue> ActivateAsync(
        PlaybackOwner owner, string id, long revision, PlaybackSession next, CancellationToken cancellationToken) =>
        UpdateAsync(owner, revision, session => Task.FromResult(Activate(owner, id, session, next)), cancellationToken);

    internal async Task<PlaybackQueue> UpdateAsync(
        PlaybackOwner owner,
        long revision,
        Func<PlaybackSession, Task<PlaybackSession>> update,
        CancellationToken cancellationToken)
    {
        if (revision < 0)
            throw new ApiException(ApiErrors.InvalidRequest);

        var gate = Gate(owner);
        await gate.WaitAsync(cancellationToken);
        try
        {
            var session = GetSession(owner, revision);
            var next = WithoutDisconnectedSources(owner, await update(session));
            var queue = next.Queue with { Revision = revision + 1 };
            cache.Set(owner, next with { Queue = queue }, QueueLifetime);

            return queue;
        }
        finally
        {
            gate.Release();
        }
    }

    private SemaphoreSlim Gate(PlaybackOwner owner) => gates[(uint)owner.GetHashCode() % gates.Length];

    private PlaybackSession Activate(PlaybackOwner owner, string id, PlaybackSession session, PlaybackSession next)
    {
        var item = GetReservation(owner, id);
        var active = item.State.Activate(clock.GetUtcNow(), next.Queue.Revision, session.Queue.Revision);
        var ready = item.Preparation;
        var selected = next.Queue.Current!;
        if (item.Preload is { } preload && (selected.EntryId != preload.EntryId
            || selected.Track.TrackId != ready.Track.TrackId || selected.SourceId != ready.SourceId))
            throw new PlaybackException(PlaybackErrorCode.QueueChanged);

        var resume = selected.EntryId == session.Queue.Current?.EntryId;
        var entry = selected with { Track = ready.Track, EntryId = resume ? selected.EntryId : id };
        var recent = resume ? session.Recent : session.Recent.Append(entry.Track).TakeLast(PlaybackSession.RecentLimit).ToArray();

        cache.Set(id, item with { State = active, Next = null, Preload = null }, active.MediaExpiresAt);
        item.Activation.TrySetResult(true);
        if (!owner.Guest)
            cache.Set((owner.Id, ready.Track.TrackId), ready.Track, QueueLifetime);

        return next with { Queue = next.Queue with { Current = entry }, Recent = recent };
    }

    internal Reservation Open(string id, string? ticket)
    {
        var item = cache.Get<Reservation>(id);
        if (item is null || item.Ticket != ticket || !HasConnection(item) || !item.State.CanPlay(clock.GetUtcNow()))
            throw new ApiException(ApiErrors.InvalidTicket);

        return item;
    }

    private bool HasConnection(Reservation item) =>
        item.ConnectionId is null || item.ConnectionId == connections.Find(item.Owner)?.Id;

    private Reservation GetReservation(PlaybackOwner owner, string id)
    {
        var item = cache.Get<Reservation>(id);
        if (item is null || item.Owner != owner || !HasConnection(item))
            throw new PlaybackException(PlaybackErrorCode.PreparationNotFound);

        return item;
    }
}
