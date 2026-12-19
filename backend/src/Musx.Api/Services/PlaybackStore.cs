using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Api.Models;
using Musx.Api.Models.Responses;
using Musx.Core.Exceptions;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Persistence.Configurations;
using SavedPlayback = Musx.Core.Entities.SavedPlayback;

namespace Musx.Api.Services;

public sealed class PlaybackStore
{
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromDays(1);
    private readonly AppDbContext database;
    private readonly PlaybackTickets tickets;
    private readonly IMemoryCache cache;
    private readonly YandexConnections connections;

    public PlaybackStore(AppDbContext database, PlaybackTickets tickets, IMemoryCache cache, YandexConnections connections)
    {
        this.database = database;
        this.tickets = tickets;
        this.cache = cache;
        this.connections = connections;
    }

    public async Task<PlaybackQueue> GetQueueAsync(PlaybackOwner owner, CancellationToken cancellationToken) =>
        (await GetSessionAsync(owner, cancellationToken)).Queue;

    internal async Task<PlaybackSession> GetSessionAsync(
        PlaybackOwner owner, CancellationToken cancellationToken, long? revision = null)
    {
        var row = owner.Guest ? null : await database.SavedPlaybacks.AsNoTracking()
            .SingleOrDefaultAsync(item => item.UserId == owner.Id, cancellationToken);

        var session = Restore(owner, row);
        if (Expired(owner, session))
            session = await RefreshYandexAsync(owner, cancellationToken);

        CheckRevision(session, revision);
        return session;
    }

    private PlaybackSession Restore(PlaybackOwner owner, SavedPlayback? row)
    {
        var session = PlaybackSession.Empty;
        if (owner.Guest)
            session = cache.Get<PlaybackSession>(owner) ?? session;
        else if (row is not null)
        {
            session = JsonSerializer.Deserialize<PlaybackSession>(row.Snapshot)!;
            // Запрос радио общий для предзагрузок одной версии. В БД хранится только направление поиска.
            if (session.Discovery is not null)
            {
                var key = (owner, session.Queue.Revision);
                var discovery = cache.Get<WaveDiscovery>(key) ?? cache.Set(key, session.Discovery, CacheLifetime);
                session = session with { Discovery = discovery };
            }
            var queue = session.Queue with { PositionMs = row.PositionMs, CurrentPreparationId = row.PreparationId };
            session = session with { Queue = queue };
        }

        return session;
    }

    private static void CheckRevision(PlaybackSession session, long? revision)
    {
        if (revision is not null && session.Queue.Revision != revision)
            throw new PlaybackException(PlaybackErrorCode.QueueChanged);
    }

    // У нового хоста нет токена. Сам по себе перезапуск не означает отзыв доступа слушателем.
    private bool Expired(PlaybackOwner owner, PlaybackSession session) =>
        session.YandexHostId == connections.HostId && session.YandexConnectionId != connections.Find(owner)?.Id;

    internal Task<PlaybackSession> RefreshYandexAsync(PlaybackOwner owner, CancellationToken cancellationToken) =>
        ChangeAsync(owner, null, session =>
        {
            if (Expired(owner, session))
                return Task.FromResult(RemoveYandex(session));

            var connection = connections.Find(owner);
            if (connection is null || session.YandexHostId is null || session.YandexHostId == connections.HostId)
                return Task.FromResult(session);

            return Task.FromResult(session with { YandexHostId = connections.HostId, YandexConnectionId = connection.Id });
        }, cancellationToken);

    public Track? GetActivatedTrack(Guid userId, string trackId) => cache.Get<Track>((userId, trackId));

    public Task DisconnectYandexAsync(Guid userId, Guid? connectionId, CancellationToken cancellationToken) =>
        ChangeAsync(new PlaybackOwner(userId), null, session =>
        {
            var disconnected = connections.Disconnect(userId, connectionId);
            var remove = disconnected || connectionId is null && (session.YandexHostId is not null || ContainsYandex(session));

            return Task.FromResult(remove ? RemoveYandex(session) : session);
        }, cancellationToken);

    internal async Task<PlaybackQueue> ActivateAsync(
        PlaybackOwner owner, string id, long revision, PlaybackSession next, CancellationToken cancellationToken) =>
        (await ChangeAsync(owner, revision, _ => Task.FromResult(next), cancellationToken, id)).Queue;

    internal async Task<PlaybackQueue> UpdateAsync(
        PlaybackOwner owner, long revision, Func<PlaybackSession, Task<PlaybackSession>> update,
        CancellationToken cancellationToken) =>
        (await ChangeAsync(owner, revision, update, cancellationToken)).Queue;

    private async Task<PlaybackSession> ChangeAsync(
        PlaybackOwner owner, long? revision, Func<PlaybackSession, Task<PlaybackSession>> update,
        CancellationToken cancellationToken, string? preparationId = null)
    {
        if (revision < 0)
            throw new ApiException(ApiErrors.InvalidRequest);

        var gate = tickets.Gate(owner);
        await gate.WaitAsync(cancellationToken);
        try
        {
            // Блокировка строки защищает также от правок из второго процесса и от потери позиции
            // во время перехода. Запись реакции выполняется в той же транзакции, что и смена версии.
            await using var transaction = owner.Guest ? null : await database.Database.BeginTransactionAsync(cancellationToken);
            var row = owner.Guest ? null : await database.SavedPlaybacks
                .FromSql($"""SELECT * FROM "SavedPlaybacks" WHERE "UserId" = {owner.Id} FOR UPDATE""")
                .SingleOrDefaultAsync(cancellationToken);
            var session = Restore(owner, row);
            if (revision is not null && Expired(owner, session))
                throw new PlaybackException(PlaybackErrorCode.QueueChanged);

            CheckRevision(session, revision);
            var next = await update(session);
            if (revision is null && ReferenceEquals(next, session))
                return session;

            Reservation? activation = null;
            if (preparationId is not null)
            {
                activation = tickets.PrepareActivation(owner, preparationId, next, session.Queue.Revision);
                next = Activate(activation, session, next);
            }

            var connectionId = connections.Find(owner)?.Id;
            if (revision is not null)
            {
                if (Expired(owner, session) || !owner.Guest && connectionId is null
                    && session.YandexHostId is null && ContainsYandex(next))
                    throw new PlaybackException(PlaybackErrorCode.QueueChanged);

                if (connectionId is not null)
                    next = next with { YandexHostId = connections.HostId, YandexConnectionId = connectionId };

                next = next with { Queue = next.Queue with { Revision = revision.Value + 1 } };
            }

            var queue = next.Queue;

            if (transaction is null)
                cache.Set(owner, next, CacheLifetime);
            else
            {
                await SaveAsync(owner.Id, row, next, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                cache.Remove((owner, session.Queue.Revision));
                if (next.Discovery is not null)
                    cache.Set((owner, queue.Revision), next.Discovery, CacheLifetime);
                if (activation is not null && queue.Current is { } entry)
                    cache.Set((owner.Id, entry.Track.TrackId), entry.Track, CacheLifetime);
            }

            if (activation is not null)
                tickets.Commit(activation);

            return next;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task SaveAsync(
        Guid userId, SavedPlayback? row, PlaybackSession session, CancellationToken cancellationToken)
    {
        // Прогресс меняется чаще очереди. Обновляем его отдельно, без перезаписи JSON и смены revision.
        var queue = session.Queue;
        var snapshot = JsonSerializer.Serialize(session with
        {
            Queue = queue with { PositionMs = 0, CurrentPreparationId = null }
        });
        if (row is null)
        {
            row = new SavedPlayback { UserId = userId, Snapshot = snapshot };
            database.SavedPlaybacks.Add(row);
        }
        else
            row.Snapshot = snapshot;

        row.TrackId = queue.Current?.Track.TrackId;
        row.PositionMs = queue.PositionMs;
        if (queue.CurrentPreparationId != row.PreparationId)
        {
            row.PreparationId = queue.CurrentPreparationId;
            row.StartedAt = null;
        }

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (
            PostgresErrors.IsUniqueViolation(exception, SavedPlaybackConfiguration.PrimaryKey))
        {
            // При первой записи ещё нет строки для FOR UPDATE. Другой хост успел создать её первым.
            throw new PlaybackException(PlaybackErrorCode.QueueChanged);
        }
    }

    private static PlaybackSession Activate(Reservation item, PlaybackSession session, PlaybackSession next)
    {
        var selected = next.Queue.Current!;
        var resume = selected.EntryId == session.Queue.Current?.EntryId;
        var entry = selected with { Track = item.Preparation.Track, EntryId = resume ? selected.EntryId : item.Id };
        var recent = resume ? session.Recent : session.Recent.Append(entry.Track).TakeLast(PlaybackSession.RecentLimit).ToArray();

        return next with
        {
            Queue = next.Queue with
            {
                Current = entry,
                CurrentPreparationId = item.Id,
                PositionMs = resume ? session.Queue.PositionMs : 0
            },
            Recent = recent
        };
    }

    private static PlaybackSession RemoveYandex(PlaybackSession session)
    {
        var queue = session.Queue;

        return session with
        {
            YandexConnectionId = null,
            YandexHostId = null,
            Queue = queue with
            {
                Revision = queue.Revision + 1,
                Current = IsYandex(queue.Current) ? null : queue.Current,
                PositionMs = IsYandex(queue.Current) ? 0 : queue.PositionMs,
                CurrentPreparationId = IsYandex(queue.Current) ? null : queue.CurrentPreparationId,
                Previous = IsYandex(queue.Previous) ? null : queue.Previous,
                Upcoming = queue.Upcoming.Where(entry => !IsYandex(entry)).ToArray()
            },
            Pool = session.Pool.Where(track => !TrackFactory.IsYandex(track.TrackId)).ToArray(),
            Discovery = null
        };
    }

    private static bool ContainsYandex(PlaybackSession session) =>
        IsYandex(session.Queue.Current) || IsYandex(session.Queue.Previous) || session.Queue.Upcoming.Any(IsYandex)
        || session.Pool.Any(track => TrackFactory.IsYandex(track.TrackId));

    private static bool IsYandex(Entry? entry) => entry is not null && TrackFactory.IsYandex(entry.Track.TrackId);
}
