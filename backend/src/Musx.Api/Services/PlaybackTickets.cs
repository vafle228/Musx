using Microsoft.Extensions.Caching.Memory;
using Musx.Api.Exceptions;
using Musx.Api.Models;
using Musx.Core.Exceptions;

namespace Musx.Api.Services;

public sealed class PlaybackTickets
{
    private readonly IMemoryCache cache;
    private readonly TimeProvider clock;
    private readonly YandexConnections connections;

    // Отмена, активация билета и изменение очереди должны идти по очереди.
    // Число семафоров ограничено независимо от числа гостевых сеансов. YouTube вызываем до входа.
    private readonly SemaphoreSlim[] gates = Enumerable.Range(0, 256).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    public PlaybackTickets(IMemoryCache cache, TimeProvider clock, YandexConnections connections)
    {
        this.cache = cache;
        this.clock = clock;
        this.connections = connections;
    }

    internal void Save(MediaTicket item)
    {
        // Ещё минуту отличаем истёкшую подготовку от неизвестной. Доступ к звуку проверяется отдельно.
        cache.Set(item.Id, item, item.State.ExpiresAt.AddMinutes(1));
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

    internal SemaphoreSlim Gate(PlaybackOwner owner) => gates[(uint)owner.GetHashCode() % gates.Length];

    internal Reservation PrepareActivation(PlaybackOwner owner, string id, PlaybackSession next, long revision)
    {
        var item = GetReservation(owner, id);
        var active = item.State.Activate(clock.GetUtcNow(), next.Queue.Revision, revision);
        var selected = next.Queue.Current!;
        if (item.Preload is { } preload && (selected.EntryId != preload.EntryId
            || selected.Track.TrackId != preload.TrackId || selected.SourceId != preload.SourceId))
            throw new PlaybackException(PlaybackErrorCode.QueueChanged);

        // После предзагрузки слушатель мог выбрать строку явно или закрепить её в очереди.
        if (item.Preload is not null && item.Replacement is not null
            && selected is not { Origin: "wave", Explicit: false, Pinned: false })
            throw new PlaybackException(PlaybackErrorCode.QueueChanged);

        return item with { State = active, Next = null, Preload = null };
    }

    internal void Commit(Reservation item)
    {
        cache.Set(item.Id, item, item.State.MediaExpiresAt);
        item.Activation.TrySetResult(true);
    }

    internal bool CanResume(PlaybackOwner owner, string id) =>
        cache.Get(id) is Reservation item && item.Owner == owner && item.State.Active
        && HasConnection(item) && item.State.CanPlay(clock.GetUtcNow());

    internal MediaTicket Open(string id, string? ticket)
    {
        var item = cache.Get<MediaTicket>(id);
        if (item is null || item.Ticket != ticket || !HasConnection(item) || !item.State.CanPlay(clock.GetUtcNow()))
            throw new ApiException(ApiErrors.InvalidTicket);

        return item;
    }

    private bool HasConnection(MediaTicket item) =>
        item.ConnectionId is null || item.ConnectionId == connections.Find(item.Owner)?.Id;

    private Reservation GetReservation(PlaybackOwner owner, string id)
    {
        // Билет превью открывает звук, но не даёт подтвердить переход по очереди.
        if (cache.Get(id) is not Reservation item || item.Owner != owner || !HasConnection(item))
            throw new PlaybackException(PlaybackErrorCode.PreparationNotFound);

        return item;
    }
}
