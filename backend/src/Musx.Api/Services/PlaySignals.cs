using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Musx.Api.Factories;
using Musx.Api.Models;
using Musx.Api.Models.Responses;
using Musx.Core.Playback;
using Musx.Infrastructure.Persistence;
using Listening = Musx.Core.Entities.Listening;

namespace Musx.Api.Services;

public sealed class PlaySignals
{
    private const int GuestLimit = 1000;
    private static readonly TimeSpan GuestLifetime = TimeSpan.FromDays(1);
    private static readonly TimeSpan SessionBreak = TimeSpan.FromHours(2);
    private readonly AppDbContext database;
    private readonly IMemoryCache cache;
    private readonly WaveCatalog catalog;
    private readonly TimeProvider clock;

    public PlaySignals(AppDbContext database, IMemoryCache cache, WaveCatalog catalog, TimeProvider clock)
    {
        this.database = database;
        this.cache = cache;
        this.catalog = catalog;
        this.clock = clock;
    }

    internal async Task<string> CategoryAsync(
        PlaybackOwner owner, PlaybackSession session, Track track, string planned, string[]? likedIds,
        CancellationToken cancellationToken)
    {
        // У одной публикации данные поиска и аудио могут различаться.
        var playing = TrackFactory.Candidate(track);
        var known = new List<WaveCandidate> { playing };
        var found = session.Pool.FirstOrDefault(item => item.TrackId == track.TrackId);
        if (found is null && !TrackFactory.IsYandex(track.TrackId))
            found = catalog.Find(owner, track.TrackId);
        if (found is not null)
            known.Add(TrackFactory.Candidate(found));

        if (owner.Guest)
        {
            // Старый гостевой клиент передаёт лайки только при подготовке.
            if (likedIds is null)
                return planned;

            var likes = likedIds.Where(id => !TrackFactory.IsYandex(id)).Select(id => catalog.Find(owner, id))
                .OfType<Track>().Select(TrackFactory.Candidate);
            var profile = new WaveProfile(GuestRows(owner), [], likedIds, [], clock.GetUtcNow(), known.Concat(likes));

            return profile.Category(playing);
        }

        // Для первого отчёта достаточно публикаций с тем же ID или близкой длительностью.
        var durations = known.Select(item => item.Recording?.DurationMs).OfType<long>().DefaultIfEmpty().ToArray();
        var min = durations.Min() - Recording.DurationToleranceMs;
        var max = durations.Max() + Recording.DurationToleranceMs;
        var saved = await database.CollectionTracks.AsNoTracking()
            .Where(row => row.UserId == owner.Id && row.PlaylistId == null
                && (row.TrackId == track.TrackId || row.DurationMs >= min && row.DurationMs <= max))
            .ToArrayAsync(cancellationToken);
        if (saved.Select(row => TrackFactory.Candidate(CollectionFactory.ToTrack(row)))
            .Any(like => known.Any(like.SameRecording)))
            return WaveCategories.Favorite;

        if (planned == WaveCategories.Familiar)
            return planned;

        var history = await database.Listenings.AsNoTracking()
            .Where(row => row.UserId == owner.Id && row.ListenedMs > 0
                && (row.TrackId == track.TrackId || row.DurationMs >= min && row.DurationMs <= max))
            .ToArrayAsync(cancellationToken);

        return history.Length == 0 ? WaveCategories.New
            : new WaveProfile(history, [], [], [], clock.GetUtcNow(), known).Category(playing);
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
        if (row.LastSoundAt is not { } now || now - previous < SessionBreak)
            return;

        // До сохранения отчёта видим последнее звучание на всех устройствах, включая это.
        var last = await LastSoundAsync(owner, cancellationToken);
        if (now - last >= SessionBreak)
            row.SessionStartedAt = last + SessionBreak;
    }

    // Первый отчёт о звуке может прийти уже после перехода, в том числе на другой хост.
    // Сохраняем связь подготовки с позицией, без копирования метаданных трека из Recent.
    internal PlaybackSession Remember(
        PlaybackSession session, string preparationId, PlayContext context, string? skippedEntryId)
    {
        var play = new RecentPlay(preparationId, context.EntryId, context.Track.TrackId, context.Explicit, context.Category);
        var plays = session.Plays.Select(item => item.EntryId == skippedEntryId ? item with { Skipped = true } : item)
            .Append(play).TakeLast(PlaybackSession.RecentLimit).ToArray();

        return session with { Plays = plays };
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
        cache.Set((typeof(Listening), owner), rows.Length > GuestLimit ? rows[^GuestLimit..] : rows, GuestLifetime);
}
