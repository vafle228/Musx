using Microsoft.EntityFrameworkCore;
using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Api.Models;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Core.Exceptions;
using Musx.Core.Playback;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Providers.YouTube;
using Listening = Musx.Core.Entities.Listening;

namespace Musx.Api.Services;

public sealed class WaveService
{
    private const int Ahead = 5;
    private const int HistoryLimit = 200;
    private const int SkipLimit = 5;
    private const int PoolLimit = 60;
    private const int AlternativeCount = 5;

    private readonly WaveCatalog catalog;
    private readonly YandexConnections connections;
    private readonly CollectionService collection;
    private readonly AppDbContext database;
    private readonly TimeProvider clock;

    public WaveService(WaveCatalog catalog, YandexConnections connections, CollectionService collection,
        AppDbContext database, TimeProvider clock)
    {
        this.catalog = catalog;
        this.connections = connections;
        this.collection = collection;
        this.database = database;
        this.clock = clock;
    }

    internal Entry SelectPreload(PlaybackOwner owner, PlaybackSession session, PrepareRequest request)
    {
        Validate(request);
        var selected = SelectEntry(session.Queue, request);
        if (selected.Origin == "wave" && session.Discovery is { } discovery)
        {
            var seed = session.Queue.Upcoming.First(entry => entry.Origin == "wave").Track;
            discovery.Start(() => catalog.DiscoverInBackgroundAsync(owner, session.MoodId, seed));
        }

        return selected;
    }

    internal async Task<PlaybackSession> PlanAsync(
        PlaybackOwner owner, PlaybackSession session, PrepareRequest request, CancellationToken cancellationToken,
        bool preloaded = false)
    {
        Validate(request);
        var queue = session.Queue;
        var target = request.Target;
        if (request.SkippedEntryId is not null)
        {
            if (queue.Current is null || queue.Current.EntryId != request.SkippedEntryId)
                throw new PlaybackException(PlaybackErrorCode.QueueChanged);

            session = session with { Skipped = session.Skipped.Append(queue.Current.Track).TakeLast(SkipLimit).ToArray() };
        }

        if (target.Type == "current")
            return queue.Current is null ? throw new ApiException(ApiErrors.MissingEntry) : session;

        if (target.Type == "previous")
        {
            if (queue.Previous is null || queue.Current is null)
                throw new ApiException(ApiErrors.MissingEntry);

            return session with
            {
                Queue = queue with { Current = queue.Previous, Previous = null, Upcoming = [queue.Current, .. queue.Upcoming] }
            };
        }

        if (target.Type == "list" && target.ListId != "youtube")
            return await StartCollectionAsync(owner, session, target.ListId!, cancellationToken);

        IEnumerable<string> scrolled = [];
        var start = target.Type == "wave" || target.Type == "track" && queue.Current is null
            && catalog.Find(owner, target.TrackId!)?.Kind is TrackKinds.Music or TrackKinds.Mix;
        if (target.Type == "list")
            session = StartPlaylist(session);
        else if (!start)
        {
            var selected = target.Type == "entry"
                ? SelectEntry(queue, request)
                : EntryFactory.Create(TrackForPreparation(owner, target.TrackId!), "manual", request.SourceId);
            Entry[] remaining;
            if (request.AdvanceCount is int count)
            {
                // Пролистанные позиции не звучали. Исключаем их только на одно пополнение волны.
                scrolled = queue.Upcoming.Take(count - 1).Select(entry => entry.Track.TrackId);
                remaining = queue.Upcoming[count..];
            }
            else
                remaining = queue.Upcoming.Where(item => item.EntryId != selected.EntryId
                    && (target.Type == "entry" || item.Origin == "manual" || item.Track.TrackId != selected.Track.TrackId))
                    .ToArray();

            queue = queue with { Current = selected, Previous = queue.Current, Upcoming = remaining };
            session = session with { Queue = queue };
            if (!queue.WaveActive)
                return session;
        }

        var history = owner.Guest ? [] : await database.Listenings.AsNoTracking()
            .Where(row => row.UserId == owner.Id)
            .OrderByDescending(row => row.StartedAt).ThenByDescending(row => row.PlayId)
            .Take(HistoryLimit).ToArrayAsync(cancellationToken);
        var feedback = owner.Guest ? session.GuestFeedback : await database.WaveFeedback.AsNoTracking()
            .Where(row => row.UserId == owner.Id).ToArrayAsync(cancellationToken);
        ResolveHistoryKinds(owner, history);
        var liked = owner.Guest
            ? (request.LikedTrackIds ?? []).Select(id => catalog.Find(owner, id)).OfType<Track>().ToArray()
            : await collection.GetLikesAsync(owner.Id, cancellationToken);
        var likes = owner.Guest ? request.LikedTrackIds ?? [] : liked.Select(track => track.TrackId).ToArray();
        var profile = new WaveProfile(history, feedback, likes, session.Skipped.Select(Candidate), clock.GetUtcNow());
        var connected = connections.Find(owner) is not null;
        var known = history.Select(FromHistory).Concat(session.Recent).Concat(liked)
            .Where(track => connected || !TrackFactory.IsYandex(track.TrackId))
            .Where(track => track.Kind is TrackKinds.Music or TrackKinds.Mix && profile.Allows(track.TrackId))
            .DistinctBy(track => track.TrackId)
            .OrderByDescending(track => profile.Preference(track.TrackId)).ToArray();

        if (start)
            session = await StartAsync(owner, session, request, known, profile, cancellationToken);

        return await FillAsync(owner, session, known, profile, start || target.Type == "list", preloaded, scrolled, cancellationToken);
    }

    private static Entry SelectEntry(PlaybackQueue queue, PrepareRequest request)
    {
        var entry = request.AdvanceCount is int count
            ? queue.Upcoming.ElementAtOrDefault(count - 1)
            : queue.Upcoming.FirstOrDefault(item => item.EntryId == request.Target.EntryId);
        if (entry is null || entry.EntryId != request.Target.EntryId)
            throw new PlaybackException(PlaybackErrorCode.QueueChanged);

        return entry;
    }

    private async Task<PlaybackSession> StartAsync(
        PlaybackOwner owner, PlaybackSession session, PrepareRequest request, Track[] known, WaveProfile profile,
        CancellationToken cancellationToken)
    {
        var queue = session.Queue;
        var manual = queue.Upcoming.Where(item => item.Origin == "manual").ToArray();
        var reserved = manual.Select(item => item.Track.TrackId).ToHashSet();
        var recent = session.Recent.TakeLast(3).Select(track => track.TrackId).ToHashSet();
        var target = request.Target;
        var mood = target.MoodId;
        var favorites = known.Where(track => profile.Preference(track.TrackId) > 0).ToArray();
        var seed = target.TrackId;
        if (mood is null && seed is null)
        {
            var starters = WaveCatalog.Playlist.Where(track => track.Kind == TrackKinds.Music && profile.Allows(track.TrackId));
            var options = favorites.Concat(starters.Shuffle()).Concat(WaveCatalog.Reserve.Where(t => profile.Allows(t.TrackId)))
                .Where(track => !reserved.Contains(track.TrackId)).ToArray();

            seed = (options.FirstOrDefault(track => !recent.Contains(track.TrackId))
                ?? options.FirstOrDefault(track => track.TrackId != queue.Current?.Track.TrackId))?.TrackId
                ?? throw new ApiException(ApiErrors.EmptyWave);
        }

        // Если любимый трек звучал только что, начинаем с открытия из его радио.
        var radio = target.TrackId ?? favorites.FirstOrDefault()?.TrackId ?? seed;
        var station = radio is null ? null : known.FirstOrDefault(track => track.TrackId == radio)
            ?? TrackForPreparation(owner, radio);
        var pool = await catalog.DiscoverAsync(owner, mood, station, cancellationToken);
        var discovery = pool.FirstOrDefault(track => profile.Allows(track.TrackId)
            && !reserved.Contains(track.TrackId) && !recent.Contains(track.TrackId));
        var first = mood is not null
            ? discovery ?? throw new ApiException(ApiErrors.EmptyWave)
            : radio != seed && discovery is not null
                ? discovery
                : known.FirstOrDefault(track => track.TrackId == seed) ?? TrackForPreparation(owner, seed!);

        var current = EntryFactory.Create(first, target.Type == "wave" ? "wave" : "manual", request.SourceId);

        return session with
        {
            Queue = new PlaybackQueue(queue.Revision, current, queue.Current, manual, true),
            Pool = pool,
            Omitted = [],
            MoodId = mood
        };
    }

    private async Task<PlaybackSession> FillAsync(
        PlaybackOwner owner, PlaybackSession session, Track[] known, WaveProfile profile, bool start, bool preloaded,
        IEnumerable<string> scrolled, CancellationToken cancellationToken)
    {
        var queue = session.Queue;
        var current = queue.Current!.Track;
        var remaining = Math.Max(0, Ahead - queue.Upcoming.Count(item => item.Origin == "wave"));
        var recent = session.Recent.Append(current).Select(Candidate).ToArray();
        var upcoming = queue.Upcoming.Select(item => Candidate(item.Track) with { Manual = item.Origin == "manual" }).ToArray();
        var pool = session.Pool;
        var omitted = session.Omitted.Concat(scrolled).ToHashSet();
        var used = recent.Concat(upcoming).Select(track => track.TrackId).Concat(omitted).ToHashSet();
        var previous = queue.Previous?.Track;
        var newSeed = previous is not null && session.MoodId is null && profile.Allows(previous.TrackId)
            && profile.Preference(previous.TrackId) > 0 && previous.Kind is TrackKinds.Music or TrackKinds.Mix;

        var discovery = start ? null : session.Discovery;
        var available = pool.Count(track => !used.Contains(track.TrackId) && profile.Allows(track.TrackId));
        if (!start && remaining > 0 && (newSeed || available < remaining + 2))
        {
            var fresh = preloaded
                ? discovery?.Ready
                : await catalog.DiscoverAsync(owner, session.MoodId, newSeed ? previous : current, cancellationToken);
            if (fresh is not null)
            {
                pool = fresh.Concat(pool).DistinctBy(track => track.TrackId).Take(PoolLimit).ToArray();
                available = pool.Count(track => !used.Contains(track.TrackId) && profile.Allows(track.TrackId));
                discovery = null;
            }
        }

        if (available < remaining + Ahead + 2)
            discovery ??= new WaveDiscovery();

        var favorites = known.Where(track => profile.Preference(track.TrackId) > 0).ToArray();
        var byId = pool.Concat(favorites).Concat(WaveCatalog.Reserve).DistinctBy(track => track.TrackId)
            .ToDictionary(track => track.TrackId);
        WaveRanking[] sources =
        [
            Ranking(2, pool, omitted),
            Ranking(1, favorites, omitted),
            Ranking(0.2, WaveCatalog.Reserve, omitted)
        ];
        var selected = profile.Pick(sources, recent, upcoming, remaining + AlternativeCount);

        // Когда источник не ответил и запас исчерпан, разрешаем старые треки по одному.
        for (var offset = 1; selected.Length == 0 && remaining > 0 && offset < recent.Length; offset++)
            selected = profile.Pick(sources, recent[offset..], upcoming, remaining);

        var additions = selected.Take(remaining).Select(id => EntryFactory.Create(byId[id], "wave"));

        return session with
        {
            Queue = queue with { Upcoming = [.. queue.Upcoming, .. additions] },
            Pool = pool,
            Discovery = discovery,
            Alternatives = selected.Skip(remaining).Select(id => byId[id]).ToArray()
        };
    }

    private async Task<PlaybackSession> StartCollectionAsync(
        PlaybackOwner owner, PlaybackSession session, string listId, CancellationToken cancellationToken)
    {
        if (owner.Guest)
            throw new ApiException(ApiErrors.Unauthorized);

        var tracks = listId switch
        {
            "likes" => await collection.GetAllLikesAsync(owner.Id, cancellationToken),
            _ when Guid.TryParse(listId, out var id) => await collection.GetPlaylistAsync(owner.Id, id, cancellationToken),
            _ => await collection.GetAlbumAsync(owner.Id, listId, cancellationToken)
        };
        if (tracks.Length == 0)
            throw new ApiException(ApiErrors.MissingEntry);

        if (connections.Find(owner) is null)
        {
            tracks = tracks.Where(track => !TrackFactory.IsYandex(track.TrackId)).ToArray();
            if (tracks.Length == 0)
                throw new ApiException(ApiErrors.YandexNotConnected);
        }

        var queue = session.Queue;
        var manual = queue.Upcoming.Where(entry => entry.Origin == "manual");
        var rest = tracks.Skip(1).Select(track => EntryFactory.Create(track, "list"));

        return session with
        {
            Queue = new PlaybackQueue(queue.Revision, EntryFactory.Create(tracks[0], "list"),
                queue.Current, [.. rest, .. manual]),
            Pool = [],
            Discovery = null,
            Omitted = [],
            Alternatives = [],
            MoodId = null
        };
    }

    private static PlaybackSession StartPlaylist(PlaybackSession session)
    {
        var queue = session.Queue;
        var list = WaveCatalog.Playlist.Select(track => EntryFactory.Create(track, "wave")).ToArray();
        var manual = queue.Upcoming.Where(entry => entry.Origin == "manual");

        return session with
        {
            Queue = new PlaybackQueue(queue.Revision, list[0], queue.Current, [.. manual, .. list.Skip(1)], true),
            Pool = [],
            Omitted = [],
            MoodId = null
        };
    }

    private static void Validate(PrepareRequest request)
    {
        var target = request.Target;
        if (target is null || request.LikedTrackIds?.Any(id => !TrackFactory.IsValidId(id)) == true
            || request.Preload && target.Type != "entry"
            || (request.SkippedEntryId is not null || request.AdvanceCount is not null)
                && (request.Preload || target.Type != "entry"))
            throw new ApiException(ApiErrors.InvalidRequest);

        var valid = target switch
        {
            { Type: "track", TrackId: not null, MoodId: null, EntryId: null, ListId: null } => true,
            { Type: "wave", EntryId: null, ListId: null } => target.TrackId is null || target.MoodId is null,
            { Type: "list", TrackId: null, MoodId: null, EntryId: null } =>
                target.ListId is "youtube" or "likes" || Guid.TryParse(target.ListId, out _)
                    || target.ListId is { } key && key.StartsWith("yt_", StringComparison.Ordinal)
                        && YouTubeSearch.IsAlbumId(key[3..]),
            { Type: "entry", EntryId: { Length: > 0 }, TrackId: null, MoodId: null, ListId: null } => true,
            { Type: "current" or "previous", TrackId: null, MoodId: null, EntryId: null, ListId: null } => true,
            _ => false
        };
        if (!valid || request.SourceId is not null && target.TrackId is null)
            throw new ApiException(ApiErrors.InvalidRequest);

        if (target.TrackId is not null)
            EntryFactory.ValidateTrack(target.TrackId, request.SourceId);
    }

    // Для ID по прямой ссылке название и длительность узнаем при разрешении аудио.
    private Track TrackForPreparation(PlaybackOwner owner, string id) => catalog.Find(owner, id)
        ?? TrackFactory.Create(id, "", "", TimeSpan.Zero, TrackKinds.Uncertain);

    private void ResolveHistoryKinds(PlaybackOwner owner, IEnumerable<Listening> history)
    {
        // До MX-005 тип не сохранялся. Узнаём миксы до оценки времени прослушивания.
        foreach (var row in history.Where(row => row.Kind == TrackKinds.Uncertain))
        {
            var duration = TimeSpan.FromMilliseconds(row.DurationMs);
            row.Kind = catalog.Find(owner, row.TrackId)?.Kind
                ?? YouTubeMusicFilter.Classify("", row.Title, row.Artist, "", duration) ?? TrackKinds.Uncertain;
        }
    }

    private static Track FromHistory(Listening row) =>
        TrackFactory.Create(row.TrackId, row.Title, row.Artist, TimeSpan.FromMilliseconds(row.DurationMs), row.Kind)
            with { CoverUrl = row.CoverUrl };

    private static WaveRanking Ranking(double weight, Track[] tracks, HashSet<string> omitted) =>
        new(weight, tracks.Where(track => !omitted.Contains(track.TrackId)).Select(Candidate));

    private static WaveCandidate Candidate(Track track) => new(track.TrackId, track.Artist, track.Kind);
}
