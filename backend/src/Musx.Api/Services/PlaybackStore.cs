using Microsoft.Extensions.Caching.Memory;
using Musx.Api.Exceptions;
using Musx.Api.Models;
using Musx.Api.Models.Responses;
using Musx.Core.Exceptions;
using Musx.Infrastructure.Providers.YouTube.Models;

namespace Musx.Api.Services;

// До MX-004 очередь принадлежит сеансу открытого плеера и живёт в одном процессе API.
public sealed class PlaybackStore
{
    private static readonly PlaybackQueue Empty = new(0, null, null, []);
    private static readonly TimeSpan QueueLifetime = TimeSpan.FromDays(1);

    private readonly IMemoryCache cache;
    private readonly TimeProvider clock;

    // Проверка версии и обновление двух записей кэша должны быть неделимы для подтверждения
    // и отмены. Внутри секции нет сетевых операций. Читатели получают неизменяемые снимки.
    private readonly Lock gate = new();

    public PlaybackStore(IMemoryCache cache, TimeProvider clock)
    {
        this.cache = cache;
        this.clock = clock;
    }

    public PlaybackQueue GetQueue(Guid owner) => cache.Get<PlaybackQueue>(owner) ?? Empty;

    internal void Save(Reservation item)
    {
        // Ещё минуту отличаем истёкшую подготовку от неизвестной. Доступ к звуку проверяется отдельно.
        cache.Set(item.Preparation.PreparationId, item, item.State.ExpiresAt.AddMinutes(1));
    }

    public void Cancel(Guid owner, string id)
    {
        lock (gate)
        {
            var item = GetReservation(owner, id);
            item.State.EnsurePending(clock.GetUtcNow());

            cache.Remove(id);
        }
    }

    public PlaybackQueue Activate(Guid owner, string id, long revision)
    {
        lock (gate)
        {
            var item = GetReservation(owner, id);
            var queue = GetQueue(owner);
            var active = item.State.Activate(clock.GetUtcNow(), revision, queue.Revision);

            var ready = item.Preparation;
            var entry = new Entry(id, ready.Track, ready.SourceId, ready.SelectionMode);
            var next = new PlaybackQueue(queue.Revision + 1, entry, queue.Current, []);

            cache.Set(id, item with { State = active }, active.MediaExpiresAt);
            cache.Set(owner, next, QueueLifetime);

            return next;
        }
    }

    public PreparedAudio Open(string id, string? ticket)
    {
        var item = cache.Get<Reservation>(id);
        if (item is null || item.Ticket != ticket || !item.State.CanPlay(clock.GetUtcNow()))
            throw new ApiException(ApiErrors.InvalidTicket);

        return item.Audio;
    }

    private Reservation GetReservation(Guid owner, string id)
    {
        var item = cache.Get<Reservation>(id);
        if (item is null || item.Owner != owner)
            throw new PlaybackException(PlaybackErrorCode.PreparationNotFound);

        return item;
    }
}
