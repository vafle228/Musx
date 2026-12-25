using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Musx.Api.Factories;
using Musx.Api.Models;
using Musx.Api.Models.Responses;
using Musx.Api.Services.Interfaces;
using Musx.Core.Playback;
using Musx.Infrastructure.Persistence;
using Listening = Musx.Core.Entities.Listening;

namespace Musx.Api.Services;

public sealed class PlaySignals
{
    private const int GuestLimit = 1000;
    private static readonly TimeSpan ReportLifetime = TimeSpan.FromDays(1);
    private static readonly TimeSpan SessionBreak = TimeSpan.FromHours(2);
    private readonly AppDbContext database;
    private readonly IMemoryCache cache;
    private readonly WaveCatalog catalog;
    private readonly IMusicCatalog musicCatalog;
    private readonly TimeProvider clock;

    public PlaySignals(AppDbContext database, IMemoryCache cache, WaveCatalog catalog, TimeProvider clock,
        IMusicCatalog musicCatalog)
    {
        this.database = database;
        this.cache = cache;
        this.catalog = catalog;
        this.musicCatalog = musicCatalog;
        this.clock = clock;
    }

    internal async Task<string> CategoryAsync(
        PlaybackOwner owner, PlaybackSession session, Track track, RecentPlay play, string[]? likedIds,
        CancellationToken cancellationToken)
    {
        // У одной публикации данные поиска и аудио могут различаться.
        var playing = TrackFactory.Candidate(track);
        var known = new List<WaveCandidate> { playing };
        if (play.CatalogRecording is { } original)
            known.Add(playing with { Recording = original });

        var found = session.Pool.FirstOrDefault(item => item.TrackId == track.TrackId);
        if (found is null && !TrackFactory.IsYandex(track.TrackId))
            found = catalog.Find(owner, track.TrackId);
        if (found is not null)
            known.Add(TrackFactory.Candidate(found));

        var snapshot = await musicCatalog.SnapshotAsync(cancellationToken);
        if (owner.Guest)
        {
            // Старый гостевой клиент передаёт лайки только при подготовке.
            if (likedIds is null)
                return play.Category!;

            var likes = likedIds.Where(id => !TrackFactory.IsYandex(id)).Select(id => catalog.Find(owner, id))
                .OfType<Track>().Select(TrackFactory.Candidate);
            var profile = new WaveProfile(GuestRows(owner), [], likedIds, [], clock.GetUtcNow(), known.Concat(likes),
                catalog: snapshot);

            return profile.Category(playing);
        }

        // Подтверждённый клип со вступлением может быть длиннее студийной версии на десятки секунд.
        var ids = snapshot.Members(track.TrackId).ToArray();
        var durations = known.Select(item => item.Recording?.DurationMs).OfType<long>().DefaultIfEmpty().ToArray();
        var min = durations.Min() - Recording.DurationToleranceMs;
        var max = durations.Max() + Recording.DurationToleranceMs;
        var saved = await database.CollectionTracks.AsNoTracking()
            .Where(row => row.UserId == owner.Id && row.PlaylistId == null
                && (ids.Contains(row.TrackId) || row.DurationMs >= min && row.DurationMs <= max))
            .ToArrayAsync(cancellationToken);
        if (saved.Select(row => TrackFactory.Candidate(CollectionFactory.ToTrack(row)))
            .Any(like => known.Any(item => like.SameRecording(item, snapshot))))
            return WaveCategories.Favorite;

        var history = await database.Listenings.AsNoTracking()
            .Where(row => row.UserId == owner.Id && row.ListenedMs > 0
                && (ids.Contains(row.TrackId) || row.DurationMs >= min && row.DurationMs <= max))
            .ToArrayAsync(cancellationToken);

        // Между планированием очереди и первым звуком слушатель мог перенести или удалить историю.
        var imports = await MatchingImportsAsync(owner.Id, ids, min, max, cancellationToken);
        return history.Length == 0 && imports.Length == 0 ? WaveCategories.New
            : new WaveProfile(history, [], [], [], clock.GetUtcNow(), known, imports: imports, catalog: snapshot)
                .Category(playing);
    }

    private async Task<WaveImport[]> MatchingImportsAsync(
        Guid userId, string[] ids, long min, long max, CancellationToken cancellationToken)
    {
        // Не передаём всю историю из PostgreSQL при каждом новом треке.
        var history = await database.Database.SqlQuery<string?>($"""
            SELECT jsonb_object_agg(event.key, event.value)::text AS "Value"
            FROM "TasteImports" i CROSS JOIN LATERAL jsonb_each(i."History") AS event
            WHERE i."UserId" = {userId} AND i."Source" = {TasteImportService.Provider}
              AND (event.value->'Track'->>'TrackId' = ANY({ids})
                OR (event.value->'Track'->'Sources'->0->>'DurationMs')::bigint BETWEEN {min} AND {max})
            """).SingleAsync(cancellationToken);

        return ImportedListening.ReadHistory(history).Select(pair => pair.Value.ToWaveImport(pair.Key)).ToArray();
    }

    internal Task<Listening[]> WaveHistoryAsync(PlaybackOwner owner, CancellationToken cancellationToken) =>
        owner.Guest
            ? Task.FromResult(GuestRows(owner).OrderByDescending(row => row.StartedAt)
                .Select(row => row.Snapshot()).ToArray())
            : database.Listenings.AsNoTracking().Where(row => row.UserId == owner.Id)
                .OrderByDescending(row => row.StartedAt).ToArrayAsync(cancellationToken);

    internal Task<DateTimeOffset?> LastSoundAsync(PlaybackOwner owner, CancellationToken cancellationToken) =>
        owner.Guest
            ? Task.FromResult(GuestRows(owner).Max(row => row.LastSoundAt))
            : database.Listenings.Where(row => row.UserId == owner.Id)
                .MaxAsync(row => row.LastSoundAt, cancellationToken);

    internal static DateTimeOffset? MoodSince(IEnumerable<Listening> history, DateTimeOffset? moodSince) =>
        history.Select(row => row.SessionStartedAt).Append(moodSince).Max();

    internal async Task<bool> NeedsRefreshAsync(
        PlaybackOwner owner, PlaybackSession session, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!session.Queue.WaveActive || session.Queue.Current is null)
            return false;

        var last = await LastSoundAsync(owner, cancellationToken);
        var refreshed = session.RefreshedAt ?? DateTimeOffset.MinValue;
        if (last.HasValue && now - last >= SessionBreak && refreshed < last + SessionBreak)
            return true;

        // Запрос на обновление очереди и первый отчёт после паузы могут обогнать друг друга.
        return owner.Guest
            ? GuestRows(owner).Any(row => row.SessionStartedAt > refreshed)
            : await database.Listenings.AnyAsync(row => row.UserId == owner.Id
                && row.SessionStartedAt > refreshed, cancellationToken);
    }

    internal async Task DetectBreakAsync(
        PlaybackOwner owner, Listening row, DateTimeOffset? previous, CancellationToken cancellationToken)
    {
        if (row.LastSoundAt is not { } now || now == previous)
            return;

        if (row.Offline)
        {
            await InsertOfflineSoundAsync(row, previous, now, cancellationToken);
            return;
        }

        if (now - previous < SessionBreak)
            return;

        // До сохранения отчёта видим последнее звучание на всех устройствах, включая это.
        var last = await LastSoundAsync(owner, cancellationToken);
        if (now - last >= SessionBreak)
        {
            row.SessionStartedAt = last + SessionBreak;
            if (previous.HasValue)
                row.ResumedAt = now;
        }
    }

    private async Task InsertOfflineSoundAsync(
        Listening row, DateTimeOffset? previous, DateTimeOffset end, CancellationToken cancellationToken)
    {
        // Восстанавливаем интервал звука, даже если первым пришёл итоговый отчёт о длинном миксе.
        var start = previous ?? (row.StartedAt < end ? row.StartedAt : end);
        var history = database.Listenings.Where(item => item.UserId == row.UserId && item.PlayId != row.PlayId);
        var last = previous ?? await history.Where(item => item.LastSoundAt <= start)
            .MaxAsync(item => item.LastSoundAt, cancellationToken);

        // Короткая песня с другого устройства может целиком прозвучать внутри микса.
        // Ближайший перерыв определяет начало звучания, даже если микс закончился позже песни.
        // Если пауза уже закрыта или весь отчёт предшествует ей, учитываем исходное начало.
        // Для старых строк без времени возобновления остаётся только время последнего отчёта.
        var breakAfterEnd = end + SessionBreak;
        var sounds = history.Where(item => item.LastSoundAt > start).Select(item => new
        {
            Row = item,
            First = item.StartedAt < item.SessionStartedAt && item.SessionStartedAt < breakAfterEnd
                ? item.ResumedAt ?? item.LastSoundAt
                : item.StartedAt > item.LastSoundAt ? item.LastSoundAt : item.StartedAt
        });
        var following = sounds.Where(sound => sound.Row.LastSoundAt > end)
            .OrderBy(sound => sound.First).ThenByDescending(sound => sound.Row.SessionStartedAt != null)
            .Take(1);
        var within = sounds.Where(sound => sound.Row.LastSoundAt <= end);
        var overlap = within.Where(sound => sound.Row.SessionStartedAt == null && sound.First <= start)
            .OrderByDescending(sound => sound.Row.LastSoundAt).Take(1);
        var later = await within.Where(sound => sound.Row.SessionStartedAt != null).Concat(overlap).Concat(following)
            .ToArrayAsync(cancellationToken);
        foreach (var sound in later)
        {
            var next = sound.Row;
            // При возобновлении одного запуска его LastSoundAt уже перезаписан.
            // Начало предшествующей паузы известно из сохранённой границы.
            var pausedAt = next.SessionStartedAt - SessionBreak;
            if (pausedAt >= end)
                continue;
            if (pausedAt < start && (last is null || pausedAt > last))
                last = pausedAt;

            if (sound.First <= start)
            {
                last = start;
                continue;
            }

            next.SessionStartedAt = sound.First >= breakAfterEnd ? breakAfterEnd : null;
        }

        if (start - last >= SessionBreak)
            row.SessionStartedAt = last + SessionBreak;
    }

    // Последние подготовки нужны для продолжения и автоповтора. Если первый отчёт опаздывает,
    // сохраняем связь с позицией и после вытеснения карточки из Recent, в том числе для другого хоста.
    internal async Task<RecentPlay[]> RememberAsync(
        PlaybackOwner owner, PlaybackSession session, RecentPlay current,
        string? skippedEntryId, CancellationToken cancellationToken)
    {
        var plays = session.Plays.Select(item => item.EntryId == skippedEntryId ? item with { Skipped = true } : item)
            .Append(current).ToArray();
        if (plays.Length <= PlaybackSession.RecentLimit)
            return plays;

        var older = plays[..^PlaybackSession.RecentLimit];
        var recent = plays[^PlaybackSession.RecentLimit..];
        var now = clock.GetUtcNow();
        var cutoff = now - ReportLifetime;
        var candidates = older.Where(play => play.ActivatedAt > cutoff).ToArray();
        if (candidates.Length == 0)
            return recent;

        // У продолжения другой билет, но тот же EntryId. Отчёт одной подготовки не подтверждает
        // остальные. Пока билет действует, автоповтор также может прислать новый playId.
        var resumed = plays.Where(play => play.PreparationId != play.EntryId).Select(play => play.EntryId).ToHashSet();
        var ids = candidates.Where(play => !resumed.Contains(play.EntryId) && play.MediaExpiresAt <= now)
            .Select(play => play.EntryId).ToArray();
        var reported = ids.Length == 0 ? [] : owner.Guest
            ? GuestRows(owner).Select(row => row.EntryId).Intersect(ids).ToHashSet()
            : await database.Listenings.Where(row => row.UserId == owner.Id && ids.Contains(row.EntryId!))
                .Select(row => row.EntryId).ToHashSetAsync(cancellationToken);
        var pending = candidates.Where(play => !reported.Contains(play.EntryId)).Select(play => play with
        {
            PendingTrack = play.PendingTrack ?? session.Recent.LastOrDefault(track => track.TrackId == play.TrackId)
        });

        return [.. pending, .. recent];
    }

    internal Task SkipAsync(PlaybackOwner owner, string entryId, CancellationToken cancellationToken) =>
        database.Listenings.Where(row => row.UserId == owner.Id && row.EntryId == entryId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Skipped, true), cancellationToken);

    internal void SkipGuest(PlaybackOwner owner, string entryId)
    {
        var rows = GuestRows(owner);
        if (rows.Any(row => row.EntryId == entryId))
            SaveGuest(owner, rows.Select(row => row.EntryId == entryId ? Skip(row) : row).ToArray());
    }

    private static Listening Skip(Listening row)
    {
        var copy = row.Snapshot();
        copy.Skipped = true;
        return copy;
    }

    internal PlaybackSession GuestSession(PlaybackOwner owner) => cache.Get<PlaybackSession>(owner) ?? PlaybackSession.Empty;

    // Писатели под блокировкой очереди публикуют новый снимок. Волна читает его без блокировки.
    internal Listening[] GuestRows(PlaybackOwner owner) => cache.Get<Listening[]>((typeof(Listening), owner)) ?? [];

    internal void SaveGuest(PlaybackOwner owner, Listening[] rows) =>
        cache.Set((typeof(Listening), owner), rows.Length > GuestLimit ? rows[^GuestLimit..] : rows, ReportLifetime);
}
