using Microsoft.EntityFrameworkCore;
using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Persistence.Configurations;
using Musx.Infrastructure.Providers.YouTube;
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
            || sample.StartedAt == default || !YouTubeResolver.IsValidId(sample.TrackId))
            throw new ApiException(ApiErrors.InvalidRequest);

        if (sample.SourceId != TrackFactory.YouTubeSourceId(sample.TrackId))
            throw new ApiException(ApiErrors.InvalidSource);

        // PostgreSQL хранит время с точностью до микросекунды. Повтор сверяем в той же точности.
        var ticks = sample.StartedAt.UtcTicks;
        var startedAt = new DateTimeOffset(ticks - ticks % TimeSpan.TicksPerMicrosecond, TimeSpan.Zero);

        while (true)
        {
            var row = await database.Listenings.FindAsync([userId, playId], cancellationToken)
                ?? CreateListening(userId, playId, sample, startedAt);

            if (row.TrackId != sample.TrackId || row.StartedAt != startedAt
                || !row.TryUpdate(sample.Sample, sample.PositionMs, sample.ListenedMs))
                throw new ApiException(ApiErrors.SampleConflict);

            try
            {
                await database.SaveChangesAsync(cancellationToken);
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

    private Listening CreateListening(Guid userId, Guid playId, PlaySample sample, DateTimeOffset startedAt)
    {
        var track = playback.GetActivatedTrack(userId, sample.TrackId)
            ?? throw new ApiException(ApiErrors.UnknownPlayback);

        var row = new Listening
        {
            UserId = userId,
            PlayId = playId,
            TrackId = track.TrackId,
            SourceId = sample.SourceId,
            Title = track.Title,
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
        var source = new Source(row.SourceId, row.DurationMs);
        var track = new Track(row.TrackId, row.Title, row.Artist, row.SourceId, [source], row.Kind);

        return new HistoryItem(row.PlayId, track, row.SourceId, row.StartedAt, row.PositionMs, row.ListenedMs);
    }
}
