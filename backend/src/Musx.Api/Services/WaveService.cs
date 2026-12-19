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
using static Musx.Api.Factories.TrackFactory;

namespace Musx.Api.Services;

public sealed class WaveService
{
    private const int Ahead = 5;
    private const int HistoryLimit = 200;
    private const int PoolLimit = 60;
    private const int InitialDirections = 3;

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

    internal async Task<Entry> SelectPreloadAsync(
        PlaybackOwner owner, PlaybackSession session, PrepareRequest request, CancellationToken cancellationToken)
    {
        Validate(request);
        var selected = SelectEntry(session.Queue, request);
        if (selected.Origin == "wave" && session.Discovery is { Pending: null } discovery)
        {
            var seed = discovery.Direction
                ?? new WaveSeed(session.Queue.Upcoming.First(entry => entry.Origin == "wave").Track);
            if (!owner.Guest && session.MoodId is null)
            {
                // Оценка могла измениться на другом устройстве после выдачи очереди.
                var taste = await LoadTasteAsync(owner, cancellationToken);
                var declined = (taste?.Answers ?? []).Where(item => item.Answer == "less_similar")
                    .Select(item => new WaveTaste(Candidate(item.Track), false));
                var profile = new WaveProfile([], [], [], [], clock.GetUtcNow(), taste: declined);
                seed = discovery.Direction is null ? RadioSeed(seed.Track, profile) : Direction(seed.Track, profile);
            }
            discovery.Start(seed, () => catalog.DiscoverInBackgroundAsync(owner, session.MoodId, seed));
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

            session = session with
            {
                Skipped = session.Skipped.Append(queue.Current.Track).TakeLast(PlaybackSession.RecentLimit).ToArray()
            };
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

        Track[] scrolled = [];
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
                // Позиции без звука откладываем отдельно от ранних пропусков, без штрафа исполнителю.
                scrolled = queue.Upcoming.Take(count - 1).Select(entry => entry.Track).ToArray();
                remaining = queue.Upcoming[count..];
            }
            else
            {
                var playing = Candidate(selected.Track);
                remaining = queue.Upcoming.Where(item => item.EntryId != selected.EntryId
                    && (target.Type == "entry" || item.Origin != "wave" || !playing.SameRecording(Candidate(item.Track))))
                    .ToArray();
            }

            queue = queue with { Current = selected, Previous = queue.Current, Upcoming = remaining };
            session = session with { Queue = queue };
            if (!queue.WaveActive)
                return session;
        }

        var (profile, favorites, directions) = await LoadPreferencesAsync(owner, session, request, cancellationToken);
        var rotation = session.Rotation.Update(directions.Select(seed => seed.Key));
        if (rotation != session.Rotation)
        {
            // Черновик не меняет радио. После сохранения оставляем выданную очередь и заменяем запас.
            session = session with { Rotation = rotation, Discovery = null, Pool = [] };
        }

        if (start)
            session = await StartAsync(owner, session, request, favorites, directions, profile, cancellationToken);

        return await FillAsync(owner, session, favorites, directions, profile, start || target.Type == "list",
            preloaded, scrolled, cancellationToken);
    }

    private async Task<(WaveProfile Profile, Track[] Favorites, WaveSeed[] Directions)> LoadPreferencesAsync(
        PlaybackOwner owner, PlaybackSession session, PrepareRequest request, CancellationToken cancellationToken)
    {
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
        var taste = owner.Guest ? null : await LoadTasteAsync(owner, cancellationToken);
        var examples = taste?.Examples ?? [];
        var answers = taste?.Answers ?? [];
        var signals = examples.Select(item => new WaveTaste(Candidate(item.Track), true, item.Kind == "artist"))
            .Concat(answers.Where(item => item.Answer is "like" or "less_similar")
                .Select(item => new WaveTaste(Candidate(item.Track), item.Answer == "like"))).ToArray();
        var library = history.Select(FromHistory).Concat(session.Recent).Concat(liked).ToArray();

        // После разрешения аудио YouTube может вернуть другие название и канал для того же ID.
        var profile = new WaveProfile(history, feedback, likes, session.Skipped.Select(Candidate), clock.GetUtcNow(),
            library.Concat(session.Pool).Select(Candidate).Concat(signals.Select(item => item.Track)), signals);
        var connected = connections.Find(owner) is not null;
        var favorites = library
            .Where(track => profile.Preference(track.TrackId) > 0)
            .Where(track => connected || !IsYandex(track.TrackId))
            .Where(track => track.Kind is TrackKinds.Music or TrackKinds.Mix && profile.Allows(Candidate(track)))
            .DistinctBy(track => track.TrackId)
            .OrderByDescending(track => profile.Preference(track.TrackId)).ToArray();

        // Сначала берём по одному примеру каждого исполнителя, затем вторые песни и так далее.
        var directions = examples.Select(item => item.Track)
            .Concat(answers.Where(item => item.Answer == "like").Select(item => item.Track))
            .Where(track => connected || !IsYandex(track.TrackId))
            .DistinctBy(track => track.TrackId)
            .Where(track => profile.Allows(Candidate(track)))
            .GroupBy(track => WaveCandidate.NormalizeArtist(track.Artist), StringComparer.OrdinalIgnoreCase)
            .SelectMany(group => group.Index()).OrderBy(item => item.Index)
            .Select(item => Direction(item.Item, profile)).ToArray();

        return (profile, favorites, directions);
    }

    private async Task<TasteSelection?> LoadTasteAsync(PlaybackOwner owner, CancellationToken cancellationToken)
    {
        var confirmed = await database.TastePreferences.Where(row => row.UserId == owner.Id)
            .Select(row => row.Confirmed).SingleOrDefaultAsync(cancellationToken);

        return TasteFactory.Read(confirmed);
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
        PlaybackOwner owner, PlaybackSession session, PrepareRequest request, Track[] favorites, WaveSeed[] directions,
        WaveProfile profile, CancellationToken cancellationToken)
    {
        var queue = session.Queue;
        var manual = queue.Upcoming.Where(item => item.Origin == "manual").ToArray();
        var reserved = manual.Select(item => Candidate(item.Track)).ToArray();
        var recent = session.Recent.TakeLast(3).Select(Candidate).ToArray();
        var target = request.Target;
        var mood = target.MoodId;
        var rotation = session.Rotation with { Remaining = directions.Length };
        var automatic = mood is null && target.TrackId is null;
        var seeds = automatic
            ? Enumerable.Range(0, Math.Min(InitialDirections, directions.Length))
                .Select(i => directions[(rotation.Next + i) % directions.Length]).ToArray()
            : [];
        Track? first = null;
        if (target.TrackId is { } chosen)
            first = favorites.Concat(directions.Select(seed => seed.Track)).FirstOrDefault(track => track.TrackId == chosen)
                ?? TrackForPreparation(owner, chosen);
        else if (automatic)
            first = AutomaticStarter(favorites, seeds.Where(seed => !seed.ArtistOnly).Select(seed => seed.Track),
                profile, reserved, recent, queue.Current?.Track.TrackId);

        var references = seeds.Select(seed => Candidate(seed.Track)).ToArray();
        var favorite = favorites.FirstOrDefault();
        Track[] pool;
        if (seeds.Length > 0)
        {
            var pools = await catalog.DiscoverDirectionsAsync(owner, seeds, cancellationToken);
            pool = Blend(pools, references.Select(profile.DirectionWeight).ToArray());
            rotation = rotation.Advance(seeds.Length);
        }
        else
        {
            var track = (automatic ? favorite ?? first : first) ?? WaveCatalog.Playlist[0];
            var station = automatic ? RadioSeed(track, profile) : new WaveSeed(track);
            pool = await catalog.DiscoverAsync(owner, mood, station, cancellationToken);
        }

        // Знакомая песня может звучать первой. Пример и его копии допускаем лишь в отсутствие других песен.
        var favoriteFirst = first is not null && first == favorite && profile.TrackTaste(Candidate(first)) != true
            && !references.Any(Candidate(first).SameRecording);
        if (first is null || automatic && !favoriteFirst && (seeds.Length > 0 || favorite is not null))
        {
            var discovery = pool.OrderByDescending(track => profile.TasteScore(Candidate(track))).FirstOrDefault(track =>
            {
                var candidate = Candidate(track);
                return profile.Allows(candidate) && !reserved.Any(candidate.SameRecording) && !recent.Any(candidate.SameRecording)
                    && (seeds.Length == 0 || profile.TrackTaste(candidate) != true && !references.Any(candidate.SameRecording));
            });
            first = discovery ?? first;
        }
        if (first is null)
            throw new ApiException(ApiErrors.EmptyWave);

        var current = EntryFactory.Create(first, target.Type == "wave" ? "wave" : "manual", request.SourceId);

        return session with
        {
            Queue = new PlaybackQueue(queue.Revision, current, queue.Current, manual, true),
            Pool = pool,
            Rotation = rotation,
            Omitted = [],
            Scrolled = [],
            MoodId = mood
        };
    }

    private static Track? AutomaticStarter(
        Track[] favorites, IEnumerable<Track> seeds, WaveProfile profile, WaveCandidate[] reserved, WaveCandidate[] recent,
        string? currentId)
    {
        var starters = WaveCatalog.Playlist.Where(track => track.Kind == TrackKinds.Music).Shuffle()
            .OrderByDescending(track => profile.TasteScore(Candidate(track)));
        var options = favorites.Concat(seeds).Concat(starters).Concat(WaveCatalog.Reserve)
            .Where(track => profile.Allows(Candidate(track)) && !reserved.Any(Candidate(track).SameRecording)).ToArray();

        return options.FirstOrDefault(track => !recent.Any(Candidate(track).SameRecording))
            ?? options.FirstOrDefault(track => track.TrackId != currentId);
    }

    private static WaveSeed Direction(Track track, WaveProfile profile) =>
        new(track, profile.TrackTaste(Candidate(track)) == false);

    private static WaveSeed RadioSeed(Track track, WaveProfile profile)
    {
        if (profile.TrackTaste(Candidate(track)) != false)
            return new WaveSeed(track);

        var reserve = WaveCatalog.Reserve.FirstOrDefault(item => profile.TrackTaste(Candidate(item)) is null
            && profile.Allows(Candidate(item)));

        return reserve is null ? new WaveSeed(track, ArtistOnly: true) : new WaveSeed(reserve);
    }

    private static Track[] Blend(Track[][] pools, double[] weights)
    {
        var positions = new int[pools.Length];
        var previous = -1;
        var result = new List<Track>();
        var seen = new HashSet<string>();
        while (result.Count < PoolLimit)
        {
            var next = Enumerable.Range(0, pools.Length).Where(i => positions[i] < pools[i].Length)
                .OrderBy(i => (positions[i] + 1) / weights[i]).ThenBy(i => i == previous).FirstOrDefault(-1);
            if (next < 0)
                break;

            var track = pools[next][positions[next]++];
            if (!seen.Add(track.TrackId))
                continue;

            previous = next;
            result.Add(track);
        }

        return result.ToArray();
    }

    private async Task<PlaybackSession> FillAsync(
        PlaybackOwner owner, PlaybackSession session, Track[] favorites, WaveSeed[] directions, WaveProfile profile,
        bool start, bool preloaded, Track[] scrolled, CancellationToken cancellationToken)
    {
        var queue = session.Queue;
        var current = queue.Current!.Track;
        var remaining = Math.Max(0, Ahead - queue.Upcoming.Count(item => item.Origin == "wave"));
        var recent = session.Recent.Append(current).Select(Candidate).ToArray();
        var upcoming = queue.Upcoming.Select(item => Candidate(item.Track) with { Manual = item.Origin == "manual" }).ToArray();
        var pool = session.Pool;
        var omitted = session.Scrolled.Concat(scrolled).Concat(session.Omitted).Select(Candidate).ToArray();
        var used = recent.Concat(upcoming).Concat(omitted).ToArray();
        var previous = queue.Previous?.Track;
        var newSeed = previous is not null && session.MoodId is null && profile.Allows(Candidate(previous))
            && profile.Preference(previous.TrackId) > 0 && previous.Kind is TrackKinds.Music or TrackKinds.Mix
            && profile.TrackTaste(Candidate(previous)) != false;

        var discovery = start ? null : session.Discovery;
        // Даже если направления прежние, песня уже запущенного радио могла попасть в «Не моё».
        if (session.MoodId is null && discovery?.Pending is { Seed.ArtistOnly: false } radio
            && profile.TrackTaste(Candidate(radio.Seed.Track)) == false)
            discovery = null;

        var rotation = session.Rotation;
        var direction = session.MoodId is null && rotation.Remaining > 0 ? directions[rotation.Next] : null;
        var available = CountAvailable(pool, used, profile);
        if (!start && remaining > 0 && (direction is not null || newSeed || available < remaining + 2))
        {
            Track[]? fresh = null;
            var seed = direction ?? RadioSeed(newSeed ? previous! : current, profile);
            if (preloaded && discovery?.Pending is null)
            {
                // Вкус мог измениться после предзагрузки. Позднее радио не должно задерживать переход.
                discovery ??= new WaveDiscovery { Direction = direction };
                discovery.Start(seed, () => catalog.DiscoverInBackgroundAsync(owner, session.MoodId, seed));
            }

            if (!preloaded)
                fresh = await catalog.DiscoverAsync(owner, session.MoodId, seed, cancellationToken);
            else if (discovery?.Pending is { Pool: var pending } && (pending.IsCompletedSuccessfully
                || upcoming.Length == 0 && available == 0 && CountAvailable(WaveCatalog.Reserve, used, profile) == 0))
                // На последней позиции позднюю выдачу уже некому будет забрать.
                fresh = await pending.WaitAsync(cancellationToken);

            if (fresh is not null)
            {
                if (direction is not null)
                    rotation = rotation.Advance(1);

                pool = direction is null
                    ? fresh.Concat(pool).DistinctBy(track => track.TrackId).Take(PoolLimit).ToArray()
                    : Blend([fresh, pool], [1, 1]);
                available = CountAvailable(pool, used, profile);
                discovery = null;
            }
        }

        if (session.MoodId is null && rotation.Remaining > 0)
            discovery ??= new WaveDiscovery { Direction = directions[rotation.Next] };
        else if (available < remaining + Ahead + 2)
            discovery ??= new WaveDiscovery();

        var byId = pool.Concat(favorites).Concat(WaveCatalog.Reserve).DistinctBy(track => track.TrackId)
            .ToDictionary(track => track.TrackId);
        WaveRanking[] sources =
        [
            new(2, pool.Select(Candidate).ToArray()),
            new(1, favorites.Select(Candidate).ToArray()),
            new(0.2, WaveCatalog.Reserve.Select(Candidate).ToArray())
        ];
        var selected = profile.Pick(sources, recent, upcoming, remaining, omitted);

        // Если запас исчерпан, сначала возвращаем старые пролистанные, затем прослушанные.
        // Текущий переход, ручные удаления и ранние пропуски остаются под запретом.
        for (var offset = 1; selected.Length == 0 && upcoming.Length == 0 && offset <= session.Scrolled.Length; offset++)
            selected = profile.Pick(sources, recent, upcoming, remaining, omitted[offset..]);

        for (var offset = 1; selected.Length == 0 && remaining > 0 && offset < recent.Length; offset++)
            selected = profile.Pick(sources, recent[offset..], upcoming, remaining, omitted);

        var additions = selected.Select(id => EntryFactory.Create(byId[id], "wave"));

        return session with
        {
            Queue = queue with { Upcoming = [.. queue.Upcoming, .. additions] },
            Pool = pool,
            Rotation = rotation,
            Scrolled = session.Scrolled.Concat(scrolled).TakeLast(PlaybackSession.RecentLimit).ToArray(),
            Discovery = discovery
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
            tracks = tracks.Where(track => !IsYandex(track.TrackId)).ToArray();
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
            Scrolled = [],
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
            Scrolled = [],
            MoodId = null
        };
    }

    private static void Validate(PrepareRequest request)
    {
        var target = request.Target;
        if (target is null || request.LikedTrackIds?.Any(id => !IsValidId(id)) == true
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
        ?? Create(id, "", "", TimeSpan.Zero, TrackKinds.Uncertain);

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
        Create(row.TrackId, row.Title, row.Artist, TimeSpan.FromMilliseconds(row.DurationMs), row.Kind)
            with { CoverUrl = row.CoverUrl };

    private static int CountAvailable(Track[] pool, WaveCandidate[] used, WaveProfile profile)
    {
        var available = new List<WaveCandidate>();
        foreach (var track in profile.Unused(pool.Select(Candidate), used))
        {
            if (profile.Allows(track) && !available.Any(track.SameRecording))
                available.Add(track);
        }

        // Между двумя песнями одного артиста нужен другой исполнитель. Заранее запрашиваем
        // новое радио, если оставшиеся треки трудно чередовать.
        var largest = available.GroupBy(track => track.ArtistKey, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.Count()).DefaultIfEmpty().Max();
        return Math.Min(available.Count, 2 * (available.Count - largest) + 1);
    }
}
