using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Api.Models;
using Musx.Api.Models.Responses;
using Musx.Api.Services.Interfaces;
using Musx.Core.Catalog;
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
    private readonly PlaySignals signals;
    private readonly IMusicCatalog catalog;
    private readonly TimeProvider clock;

    public PlaybackStore(AppDbContext database, PlaybackTickets tickets, IMemoryCache cache, YandexConnections connections,
        PlaySignals signals, TimeProvider clock, IMusicCatalog catalog)
    {
        this.database = database;
        this.tickets = tickets;
        this.cache = cache;
        this.connections = connections;
        this.signals = signals;
        this.catalog = catalog;
        this.clock = clock;
    }

    public async Task<PlaybackQueue> GetQueueAsync(PlaybackOwner owner, CancellationToken cancellationToken)
    {
        var session = await GetSessionAsync(owner, cancellationToken);
        var queue = session.Queue;
        if (queue.WaveActive && await signals.NeedsRefreshAsync(owner, session, clock.GetUtcNow(), cancellationToken))
            queue = queue with { WaveRefreshDue = true };

        // У сохранённой позиции есть владелец даже после того, как хост потерял его билет.
        return queue.CurrentPreparationId is { } id && !tickets.CanResume(owner, id)
            ? queue with { CurrentMediaExpired = true }
            : queue;
    }

    internal async Task<PlaybackSession> GetSessionAsync(
        PlaybackOwner owner, CancellationToken cancellationToken, long? revision = null)
    {
        var row = owner.Guest ? null : await database.SavedPlaybacks.AsNoTracking()
            .SingleOrDefaultAsync(item => item.UserId == owner.Id, cancellationToken);

        var session = Restore(owner, row);
        if (IsYandexConnectionStale(owner, session))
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
    private bool IsYandexConnectionStale(PlaybackOwner owner, PlaybackSession session) =>
        session.YandexHostId == connections.HostId && session.YandexConnectionId != connections.Find(owner)?.Id;

    public async Task<YandexConnection> ConfirmYandexAsync(
        Guid userId, string sessionHash, Guid connectionId, CancellationToken cancellationToken)
    {
        var status = await connections.ConfirmAsync(userId, sessionHash, connectionId, cancellationToken);
        if (status.Connected)
            await RefreshYandexAsync(new PlaybackOwner(userId), cancellationToken);

        return status;
    }

    private Task<PlaybackSession> RefreshYandexAsync(PlaybackOwner owner, CancellationToken cancellationToken) =>
        ChangeAsync(owner, null, session =>
        {
            if (IsYandexConnectionStale(owner, session))
                return Task.FromResult(RemoveYandex(session));

            var connection = connections.Find(owner);
            if (connection is null || session.YandexHostId is null || session.YandexHostId == connections.HostId)
                return Task.FromResult(session);

            return Task.FromResult(BindYandex(session, connection.Id));
        }, cancellationToken);

    private PlaybackSession BindYandex(PlaybackSession session, Guid connectionId) =>
        session with { YandexHostId = connections.HostId, YandexConnectionId = connectionId };

    public Track? GetActivatedTrack(Guid userId, string trackId) => cache.Get<Track>((userId, trackId));

    // Для отложенного отчёта нужна только карточка. Билет и URL аудио остаются временными.
    internal Task RememberDownloadAsync(Guid userId, Track track, CancellationToken cancellationToken) =>
        database.Database.ExecuteSqlAsync($"""
            INSERT INTO "DownloadMetadata" ("UserId", "TrackId", "Track")
            VALUES ({userId}, {track.TrackId}, {JsonSerializer.Serialize(track)}::jsonb)
            ON CONFLICT ("UserId", "TrackId") DO UPDATE SET "Track" = EXCLUDED."Track"
            """, cancellationToken);

    internal async Task<Track> GetDownloadAsync(Guid userId, string trackId, CancellationToken cancellationToken)
    {
        var metadata = await database.DownloadMetadata.AsNoTracking()
            .SingleOrDefaultAsync(row => row.UserId == userId && row.TrackId == trackId, cancellationToken)
            ?? throw new ApiException(ApiErrors.UnknownPlayback);

        return JsonSerializer.Deserialize<Track>(metadata.Track)!;
    }

    public Task DisconnectYandexAsync(Guid userId, Guid? connectionId, CancellationToken cancellationToken) =>
        ChangeAsync(new PlaybackOwner(userId), null, session =>
        {
            var disconnected = connections.Disconnect(userId, connectionId);
            var remove = disconnected || connectionId is null && (session.YandexHostId is not null || ContainsYandex(session));

            return Task.FromResult(remove ? RemoveYandex(session) : session);
        }, cancellationToken);

    // Сброс пароля уже открыл транзакцию. Снимок и сеансы устройств должны измениться вместе.
    internal async Task ClearYandexForResetAsync(Guid userId, CancellationToken cancellationToken)
    {
        var row = await LockPlaybackAsync(userId, cancellationToken);
        if (row is null)
            return;

        var owner = new PlaybackOwner(userId);
        var session = Restore(owner, row);
        if (session.YandexHostId is null && !ContainsYandex(session))
            return;

        WriteSnapshot(row, RemoveYandex(session));
        cache.Remove((owner, session.Queue.Revision));
    }

    internal Task<SavedPlayback?> LockPlaybackAsync(Guid userId, CancellationToken cancellationToken) =>
        database.SavedPlaybacks
            .FromSql($"""SELECT * FROM "SavedPlaybacks" WHERE "UserId" = {userId} FOR UPDATE""")
            .SingleOrDefaultAsync(cancellationToken);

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
            var row = owner.Guest ? null : await LockPlaybackAsync(owner.Id, cancellationToken);
            var session = Restore(owner, row);
            if (revision is not null && IsYandexConnectionStale(owner, session))
                throw new PlaybackException(PlaybackErrorCode.QueueChanged);

            CheckRevision(session, revision);
            var next = await update(session);
            if (revision is null && ReferenceEquals(next, session))
                return session;

            Reservation? activation = null;
            var skippedEntryId = next.SkippedEntryId;
            if (preparationId is not null)
            {
                activation = tickets.PrepareActivation(owner, preparationId, next, session.Queue.Revision);
                var snapshot = await catalog.SnapshotAsync(cancellationToken);
                var selected = TrackFactory.Candidate(activation.Replacement ?? next.Queue.Current!.Track).Recording;
                next = Activate(activation, session, next, snapshot);
                var current = next.Queue.Current!;
                // Радио может не вернуть исходную карточку в следующей выдаче.
                var audio = TrackFactory.Candidate(current.Track).Recording;
                var play = new RecentPlay(activation.Id, current.EntryId, current.Track.TrackId,
                    current.Explicit, current.Category, ActivatedAt: clock.GetUtcNow(),
                    CatalogRecording: selected == audio ? null : selected, MediaExpiresAt: activation.State.MediaExpiresAt);
                var plays = await signals.RememberAsync(owner, session, play, skippedEntryId, cancellationToken);
                next = next with { Plays = plays, SkippedEntryId = null };
            }

            if (revision is not null)
                next = NextRevision(owner, session, next);

            var queue = next.Queue;

            if (transaction is null)
            {
                cache.Set(owner, next, CacheLifetime);
                if (skippedEntryId is not null)
                    signals.SkipGuest(owner, skippedEntryId);
            }
            else
            {
                if (skippedEntryId is not null)
                    await signals.SkipAsync(owner, skippedEntryId, cancellationToken);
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

    private PlaybackSession NextRevision(PlaybackOwner owner, PlaybackSession session, PlaybackSession next)
    {
        // Пока готовили переход, источник мог отозвать доступ.
        var connection = connections.Find(owner);
        if (IsYandexConnectionStale(owner, session) || !owner.Guest && connection is null
            && session.YandexHostId is null && ContainsYandex(next))
            throw new PlaybackException(PlaybackErrorCode.QueueChanged);

        if (connection is not null)
            next = BindYandex(next, connection.Id);

        return next with { Queue = next.Queue with { Revision = session.Queue.Revision + 1 } };
    }

    private static void WriteSnapshot(SavedPlayback row, PlaybackSession session)
    {
        // Прогресс меняется чаще очереди. Обновляем его отдельно, без перезаписи JSON и смены revision.
        var queue = session.Queue;
        row.Snapshot = JsonSerializer.Serialize(session with
        {
            Queue = queue with { PositionMs = 0, CurrentPreparationId = null }
        });
        row.TrackId = queue.Current?.Track.TrackId;
        row.PositionMs = queue.PositionMs;
        if (queue.CurrentPreparationId != row.PreparationId)
        {
            row.PreparationId = queue.CurrentPreparationId;
            row.StartedAt = null;
        }
    }

    private async Task SaveAsync(
        Guid userId, SavedPlayback? row, PlaybackSession session, CancellationToken cancellationToken)
    {
        if (row is null)
        {
            row = new SavedPlayback { UserId = userId, Snapshot = string.Empty };
            database.SavedPlaybacks.Add(row);
        }

        WriteSnapshot(row, session);
        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (
            PostgresErrors.IsUniqueViolation(exception, SavedPlaybackConfiguration.PrimaryKey))
        {
            // При первой записи ещё нет строки для FOR UPDATE. Другой хост успел создать её первым.
            throw new PlaybackException(PlaybackErrorCode.QueueChanged, exception);
        }
    }

    private static PlaybackSession Activate(
        Reservation item, PlaybackSession session, PlaybackSession next, CatalogSnapshot snapshot)
    {
        var selected = next.Queue.Current!;
        var resume = selected.EntryId == session.Queue.Current?.EntryId;
        var track = item.Preparation.Track;
        var automatic = !resume && selected is { Origin: "wave", Explicit: false, Pinned: false };

        // Решение могло измениться после выдачи билета, пока клиент наполнял буфер.
        if (item.Replacement is not null && snapshot.Same(selected.Track.TrackId, track.TrackId) != true
            || (automatic || item.Replacement is not null) && snapshot.Hidden(track.TrackId))
            throw new PlaybackException(PlaybackErrorCode.QueueChanged);

        var entry = selected with
        {
            Track = track, SourceId = item.Preparation.SourceId, SelectionMode = item.Preparation.SelectionMode,
            EntryId = resume ? selected.EntryId : item.Id
        };
        var recent = resume ? session.Recent : session.Recent.Append(entry.Track).TakeLast(PlaybackSession.RecentLimit).ToArray();
        var upcoming = next.Queue.Upcoming;
        if (!resume && entry.Explicit && next.Queue.WaveActive)
        {
            // При открытии старой ссылки название и длительность могли стать известны только после подготовки.
            var playing = TrackFactory.Candidate(entry.Track);
            upcoming = upcoming.Where(other => other.Origin != "wave" || other.Pinned
                || !playing.SameRecording(TrackFactory.Candidate(other.Track), snapshot)).ToArray();
        }

        return next with
        {
            Queue = next.Queue with
            {
                Current = entry,
                Upcoming = upcoming,
                CurrentPreparationId = item.Id,
                PositionMs = resume ? session.Queue.PositionMs : 0
            },
            Recent = recent
        };
    }

    private static PlaybackSession RemoveYandex(PlaybackSession session)
    {
        var queue = session.Queue;
        var removeCurrent = IsYandex(queue.Current);

        return session with
        {
            YandexConnectionId = null,
            YandexHostId = null,
            Queue = queue with
            {
                Revision = queue.Revision + 1,
                Current = removeCurrent ? null : queue.Current,
                PositionMs = removeCurrent ? 0 : queue.PositionMs,
                CurrentPreparationId = removeCurrent ? null : queue.CurrentPreparationId,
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
