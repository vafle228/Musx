using Microsoft.EntityFrameworkCore;
using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Api.Models;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Persistence.Configurations;
using Listening = Musx.Core.Entities.Listening;

namespace Musx.Api.Services;

public sealed class HistoryService
{
    private readonly AppDbContext database;
    private readonly PlaybackStore playback;

    public HistoryService(AppDbContext database, PlaybackStore playback)
    {
        this.database = database;
        this.playback = playback;
    }

    public async Task<HistoryPage> GetPageAsync(
        Guid userId,
        int limit,
        string? cursor,
        CancellationToken cancellationToken)
    {
        var rows = database.Listenings.AsNoTracking().Where(row => row.UserId == userId);
        if (cursor is not null)
        {
            if (!Guid.TryParseExact(cursor, "N", out var id))
                throw new ApiException(ApiErrors.InvalidRequest);

            var time = await rows.Where(row => row.PlayId == id)
                .Select(row => (DateTimeOffset?)row.StartedAt)
                .SingleOrDefaultAsync(cancellationToken) ?? throw new ApiException(ApiErrors.InvalidRequest);

            rows = rows.Where(row => EF.Functions.LessThan(
                ValueTuple.Create(row.StartedAt, row.PlayId), ValueTuple.Create(time, id)));
        }

        var page = await rows.OrderByDescending(row => row.StartedAt)
            .ThenByDescending(row => row.PlayId)
            .Take(limit + 1)
            .ToListAsync(cancellationToken);

        var items = page.Take(limit).Select(ToItem).ToArray();
        var nextCursor = page.Count > limit ? items[^1].PlayId.ToString("N") : null;

        return new HistoryPage(items, nextCursor);
    }

    public async Task RecordAsync(Guid userId, Guid playId, PlaySample sample, CancellationToken cancellationToken)
    {
        if (playId == Guid.Empty || sample.PositionMs < 0 || sample.ListenedMs < 0
            || sample.StartedAt == default || !TrackFactory.IsValidId(sample.TrackId))
            throw new ApiException(ApiErrors.InvalidRequest);

        if (sample.SourceId != TrackFactory.SourceId(sample.TrackId))
            throw new ApiException(ApiErrors.InvalidSource);

        // PostgreSQL хранит время с точностью до микросекунды. Повтор сверяем в той же точности.
        var ticks = sample.StartedAt.UtcTicks;
        var startedAt = new DateTimeOffset(ticks - ticks % TimeSpan.TicksPerMicrosecond, TimeSpan.Zero);

        while (true)
        {
            var row = await database.Listenings.FindAsync([userId, playId], cancellationToken)
                ?? await CreateListeningAsync(userId, playId, sample, startedAt, cancellationToken);

            var newer = sample.Sample > row.Sample;
            if (row.TrackId != sample.TrackId || row.StartedAt != startedAt
                || !row.TryUpdate(sample.Sample, sample.PositionMs, sample.ListenedMs))
                throw new ApiException(ApiErrors.SampleConflict);

            if (!newer)
                return;

            try
            {
                await SaveAsync(row, sample.PreparationId, cancellationToken);
                return;
            }
            catch (DbUpdateConcurrencyException)
            {
                // Другое обновление уже изменило Sample. Повторяем проверку по новому значению.
                database.Entry(row).State = EntityState.Detached;
            }
            catch (DbUpdateException exception) when (
                PostgresErrors.IsUniqueViolation(exception, ListeningConfiguration.PrimaryKey))
            {
                // Два первых запроса одного запуска могли одновременно не найти строку.
                database.Entry(row).State = EntityState.Detached;
            }
        }
    }

    private async Task SaveAsync(Listening row, string? preparationId, CancellationToken cancellationToken)
    {
        if (preparationId is null)
        {
            await database.SaveChangesAsync(cancellationToken);
            return;
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await database.SaveChangesAsync(cancellationToken);

        // На втором устройстве даже у той же позиции очереди будет другая подготовка.
        // Время сравниваем лишь для повторов на одном билете, без сравнения часов устройств.
        var position = row.PositionMs >= row.DurationMs ? 0 : row.PositionMs;
        await database.SavedPlaybacks
            .Where(item => item.UserId == row.UserId && item.PreparationId == preparationId && item.TrackId == row.TrackId
                && (item.StartedAt == null || item.StartedAt <= row.StartedAt))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.PositionMs, position)
                .SetProperty(item => item.StartedAt, row.StartedAt), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task<Listening> CreateListeningAsync(
        Guid userId, Guid playId, PlaySample sample, DateTimeOffset startedAt, CancellationToken cancellationToken)
    {
        var track = playback.GetActivatedTrack(userId, sample.TrackId);
        if (track is null)
        {
            var queue = await playback.GetQueueAsync(new PlaybackOwner(userId), cancellationToken);
            if (queue.Current?.Track.TrackId != sample.TrackId)
                throw new ApiException(ApiErrors.UnknownPlayback);

            track = queue.Current.Track;
        }

        var row = new Listening
        {
            UserId = userId,
            PlayId = playId,
            TrackId = track.TrackId,
            SourceId = sample.SourceId,
            Title = track.Title,
            CoverUrl = track.CoverUrl,
            Artist = track.Artist,
            Kind = track.Kind,
            DurationMs = track.Sources[0].DurationMs,
            StartedAt = startedAt
        };

        database.Listenings.Add(row);

        return row;
    }

    private static HistoryItem ToItem(Listening row)
    {
        var track = TrackFactory.Create(row.TrackId, row.Title, row.Artist, TimeSpan.FromMilliseconds(row.DurationMs), row.Kind)
            with { CoverUrl = row.CoverUrl };

        return new HistoryItem(row.PlayId, track, row.SourceId, row.StartedAt, row.PositionMs, row.ListenedMs);
    }
}
