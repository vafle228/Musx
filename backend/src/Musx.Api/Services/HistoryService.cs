using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Api.Models;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Core.Playback;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Persistence.Configurations;
using Listening = Musx.Core.Entities.Listening;

namespace Musx.Api.Services;

public sealed class HistoryService
{
    private readonly AppDbContext database;
    private readonly PlaybackStore playback;
    private readonly PlaybackTickets tickets;
    private readonly PlaySignals signals;
    private readonly TimeProvider clock;

    public HistoryService(
        AppDbContext database, PlaybackStore playback, PlaybackTickets tickets, PlaySignals signals, TimeProvider clock)
    {
        this.database = database;
        this.playback = playback;
        this.tickets = tickets;
        this.signals = signals;
        this.clock = clock;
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

    public async Task RecordAsync(
        PlaybackOwner owner, Guid playId, PlaySample sample, CancellationToken cancellationToken)
    {
        if (playId == Guid.Empty || sample.PositionMs < 0 || sample.ListenedMs < 0
            || sample.Offline && (owner.Guest || sample.PreparationId is not null || sample.LikedTrackIds is not null)
            || !PlayedRanges.IsValid(sample.PlayedRangesMs, sample.ListenedMs)
            || sample.MediaDurationMs is <= 0 || sample.MediaDurationMs.HasValue && !sample.Ended
            || sample.StartedAt == default || !TrackFactory.IsValidId(sample.TrackId)
            || sample.LikedTrackIds?.Any(id => !TrackFactory.IsValidId(id)) == true)
            throw new ApiException(ApiErrors.InvalidRequest);

        if (sample.SourceId != TrackFactory.SourceId(sample.TrackId))
            throw new ApiException(ApiErrors.InvalidSource);

        // PostgreSQL хранит время с точностью до микросекунды. Повтор сверяем в той же точности.
        var ticks = sample.StartedAt.UtcTicks;
        var startedAt = new DateTimeOffset(ticks - ticks % TimeSpan.TicksPerMicrosecond, TimeSpan.Zero);

        if (owner.Guest)
            await RecordGuestAsync(owner, playId, sample, startedAt, cancellationToken);
        else
            await RecordAccountAsync(owner, playId, sample, startedAt, cancellationToken);
    }

    private async Task RecordAccountAsync(
        PlaybackOwner owner, Guid playId, PlaySample sample, DateTimeOffset startedAt, CancellationToken cancellationToken)
    {
        // Такой же порядок блокировок, как при переходе. Если переход первым записал пропуск,
        // запоздалый первый отчёт подхватит его из снимка той же очереди.
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var download = sample.Offline ? await playback.LockDownloadAsync(owner.Id, sample.TrackId, cancellationToken) : null;
        var saved = sample.Offline ? null : await playback.LockPlaybackAsync(owner.Id, cancellationToken)
            ?? throw new ApiException(ApiErrors.UnknownPlayback);
        var row = await database.Listenings.FindAsync([owner.Id, playId], cancellationToken);
        if (row is null)
        {
            var session = saved is null ? PlaybackSession.Empty : JsonSerializer.Deserialize<PlaybackSession>(saved.Snapshot)!;
            var play = saved is null ? null : ResolvePlay(session, saved.PreparationId, sample);
            if (play?.Category is not null && await database.Listenings.AnyAsync(
                item => item.UserId == owner.Id && item.EntryId == play.EntryId, cancellationToken))
                play = play with { Category = null };

            row = await CreateListeningAsync(owner, playId, sample, startedAt, session, play, download, cancellationToken);
            database.Listenings.Add(row);
        }

        if (!await UpdateAsync(owner, row, sample, startedAt, cancellationToken))
            return;

        // Только активная подготовка может менять позицию. Для повторов на одном билете
        // сравниваем время старта, а не часы разных устройств.
        if (sample.PreparationId is not null && saved?.PreparationId == sample.PreparationId
            && saved.TrackId == row.TrackId && (saved.StartedAt is null || saved.StartedAt <= row.StartedAt))
        {
            saved.PositionMs = row.ResumePositionMs();
            saved.StartedAt = row.StartedAt;
        }

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (PostgresErrors.IsUniqueViolation(exception, ListeningConfiguration.PrimaryKey))
        {
            // Один playId одновременно пришёл для разных загрузок или для очереди и загрузки.
            throw new ApiException(ApiErrors.SampleConflict, exception);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private async Task RecordGuestAsync(
        PlaybackOwner owner, Guid playId, PlaySample sample, DateTimeOffset startedAt, CancellationToken cancellationToken)
    {
        // Гостевые отчёты и смена позиции должны видеть пропуск в одном порядке.
        var gate = tickets.Gate(owner);
        await gate.WaitAsync(cancellationToken);
        try
        {
            var rows = signals.GuestRows(owner);
            var index = Array.FindIndex(rows, item => item.PlayId == playId);
            Listening row;
            if (index < 0)
            {
                var session = signals.GuestSession(owner);
                var play = ResolvePlay(session, session.Queue.CurrentPreparationId, sample);
                if (play?.Category is not null && rows.Any(item => item.EntryId == play.EntryId))
                    play = play with { Category = null };

                row = await CreateListeningAsync(owner, playId, sample, startedAt, session, play, null, cancellationToken);
            }
            else
                row = rows[index].Snapshot();

            if (!await UpdateAsync(owner, row, sample, startedAt, cancellationToken))
                return;

            var updated = index < 0 ? [.. rows, row] : rows.ToArray();
            if (index >= 0)
                updated[index] = row;

            signals.SaveGuest(owner, updated);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<bool> UpdateAsync(
        PlaybackOwner owner, Listening row, PlaySample sample, DateTimeOffset startedAt, CancellationToken cancellationToken)
    {
        var newer = sample.Sample > row.Sample;
        var previous = row.LastSoundAt;
        var soundAt = clock.GetUtcNow();
        // Догрузка истории не должна обнулять перерыв в прослушивании в день синхронизации.
        if (sample.Offline && sample.ListenedMs < (soundAt - startedAt).TotalMilliseconds)
            soundAt = startedAt.AddMilliseconds(sample.ListenedMs);

        if (row.Offline != sample.Offline || row.TrackId != sample.TrackId || row.StartedAt != startedAt
            || !row.TryUpdate(sample.Sample, sample.PositionMs, sample.ListenedMs, sample.Ended, soundAt,
                sample.PlayedRangesMs, sample.MediaDurationMs))
            throw new ApiException(ApiErrors.SampleConflict);

        if (newer)
            await signals.DetectBreakAsync(owner, row, previous, cancellationToken);

        return newer;
    }

    private static RecentPlay? ResolvePlay(PlaybackSession session, string? currentPreparationId, PlaySample sample)
    {
        var play = session.Plays.LastOrDefault(item => item.TrackId == sample.TrackId
            && (sample.PreparationId is null || sample.PreparationId == item.PreparationId));
        if (play is not null)
            return play;

        // Снимки до MX-031 не содержат списка подготовок, а старый клиент не передавал их ID.
        if (session.Queue.Current is { } current && current.Track.TrackId == sample.TrackId
            && (sample.PreparationId is null || sample.PreparationId == currentPreparationId))
            return new RecentPlay(currentPreparationId ?? current.EntryId, current.EntryId, sample.TrackId,
                current.Explicit, current.Category);

        return sample.PreparationId is null ? null : throw new ApiException(ApiErrors.UnknownPlayback);
    }

    private async Task<Listening> CreateListeningAsync(
        PlaybackOwner owner, Guid playId, PlaySample sample, DateTimeOffset startedAt, PlaybackSession session,
        RecentPlay? play, Track? download, CancellationToken cancellationToken)
    {
        var track = download ?? play?.PendingTrack ?? (session.Queue.Current?.Track.TrackId == sample.TrackId
            ? session.Queue.Current.Track
            : session.Recent.LastOrDefault(item => item.TrackId == sample.TrackId));
        if (track is null && !owner.Guest)
            track = playback.GetActivatedTrack(owner.Id, sample.TrackId);
        if (track is null)
            throw new ApiException(ApiErrors.UnknownPlayback);

        return new Listening
        {
            UserId = owner.Id,
            PlayId = playId,
            Offline = sample.Offline,
            EntryId = play?.EntryId,
            ActivatedAt = sample.Offline ? null : play?.ActivatedAt ?? clock.GetUtcNow(),
            CatalogRecording = play?.CatalogRecording,
            Explicit = play?.Explicit ?? false,
            Category = play?.Category is null ? null
                : await signals.CategoryAsync(owner, session, track, play, sample.LikedTrackIds, cancellationToken),
            Skipped = play?.Skipped ?? false,
            TrackId = track.TrackId,
            SourceId = sample.SourceId,
            Title = track.Title,
            CoverUrl = track.CoverUrl,
            Artist = track.Artist,
            Kind = track.Kind,
            DurationMs = track.Sources[0].DurationMs,
            StartedAt = startedAt
        };
    }

    private static HistoryItem ToItem(Listening row)
    {
        var track = TrackFactory.Create(row.TrackId, row.Title, row.Artist, TimeSpan.FromMilliseconds(row.DurationMs), row.Kind)
            with { CoverUrl = row.CoverUrl };

        return new HistoryItem(row.PlayId, track, row.SourceId, row.StartedAt, row.PositionMs, row.ListenedMs);
    }
}
