using Microsoft.Extensions.Caching.Memory;
using Musx.Api.Exceptions;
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

    // Сериализуем изменения одной очереди, включая запись реакции в PostgreSQL.
    // Число семафоров ограничено независимо от числа гостевых сеансов. YouTube вызываем до входа.
    private readonly SemaphoreSlim[] gates = Enumerable.Range(0, 256).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    public PlaybackStore(IMemoryCache cache, TimeProvider clock)
    {
        this.cache = cache;
        this.clock = clock;
    }

    internal PlaybackSession GetSession(PlaybackOwner owner) => cache.Get<PlaybackSession>(owner) ?? PlaybackSession.Empty;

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
            var item = GetReservation(owner, id);
            item.State.EnsurePending(clock.GetUtcNow());

            cache.Remove(id);
            item.Activation.TrySetResult(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public Task<PlaybackQueue> ActivateAsync(
        PlaybackOwner owner, string id, long revision, CancellationToken cancellationToken) =>
        UpdateAsync(owner, revision, session => Task.FromResult(Activate(owner, id, session)), cancellationToken);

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
            var session = GetSession(owner);
            if (session.Queue.Revision != revision)
                throw new PlaybackException(PlaybackErrorCode.QueueChanged);

            var next = await update(session);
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

    private PlaybackSession Activate(PlaybackOwner owner, string id, PlaybackSession session)
    {
        var item = GetReservation(owner, id);
        var now = clock.GetUtcNow();
        item.State.EnsurePending(now);
        var next = item.Next!;
        var active = item.State.Activate(now, next.Queue.Revision, session.Queue.Revision);
        var ready = item.Preparation;
        var selected = next.Queue.Current!;
        var resume = selected.EntryId == session.Queue.Current?.EntryId;
        var entry = selected with { Track = ready.Track, EntryId = resume ? selected.EntryId : id };
        var recent = resume ? session.Recent : session.Recent.Append(entry.Track).TakeLast(PlaybackSession.RecentLimit).ToArray();

        cache.Set(id, item with { State = active, Next = null }, active.MediaExpiresAt);
        item.Activation.TrySetResult(true);
        if (!owner.Guest)
            cache.Set((owner.Id, ready.Track.TrackId), ready.Track, QueueLifetime);

        return next with { Queue = next.Queue with { Current = entry }, Recent = recent };
    }

    internal Reservation Open(string id, string? ticket)
    {
        var item = cache.Get<Reservation>(id);
        if (item is null || item.Ticket != ticket || !item.State.CanPlay(clock.GetUtcNow()))
            throw new ApiException(ApiErrors.InvalidTicket);

        return item;
    }

    private Reservation GetReservation(PlaybackOwner owner, string id)
    {
        var item = cache.Get<Reservation>(id);
        if (item is null || item.Owner != owner)
            throw new PlaybackException(PlaybackErrorCode.PreparationNotFound);

        return item;
    }
}
