using Microsoft.EntityFrameworkCore;
using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Api.Models;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Api.Services.Interfaces;
using Musx.Core.Catalog;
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
    private const int PoolLimit = 60;
    private const int InitialDirections = 3;

    private readonly WaveCatalog catalog;
    private readonly IMusicCatalog musicCatalog;
    private readonly YandexConnections connections;
    private readonly CollectionService collection;
    private readonly TasteImportService imports;
    private readonly AppDbContext database;
    private readonly TimeProvider clock;
    private readonly PlaySignals plays;
    private readonly Random random;

    public WaveService(WaveCatalog catalog, YandexConnections connections, CollectionService collection,
        TasteImportService imports, AppDbContext database, TimeProvider clock, PlaySignals plays, Random random,
        IMusicCatalog musicCatalog)
    {
        this.catalog = catalog;
        this.musicCatalog = musicCatalog;
        this.connections = connections;
        this.collection = collection;
        this.imports = imports;
        this.database = database;
        this.clock = clock;
        this.plays = plays;
        this.random = random;
    }

    internal async Task<Entry> SelectPreloadAsync(
        PlaybackOwner owner, PlaybackSession session, PrepareRequest request, CancellationToken cancellationToken)
    {
        Validate(request);
        var selected = SelectEntry(session.Queue, request);
        if (session.Queue.WaveActive && selected.Origin != "manual" && session.Discovery is { Pending: null } discovery)
        {
            var seed = discovery.Direction
                ?? new WaveSeed(session.Queue.Upcoming.First(entry => entry.Origin != "manual").Track);
            if (!owner.Guest && session.MoodId is null)
            {
                // Оценка могла измениться на другом устройстве после выдачи очереди.
                var taste = await LoadTasteAsync(owner, cancellationToken);
                var declined = (taste?.Answers ?? []).Where(item => item.Answer == "less_similar")
                    .Select(item => new WaveTaste(Candidate(item.Track), false));
                var profile = new WaveProfile([], [], [], [], clock.GetUtcNow(), taste: declined,
                    catalog: await musicCatalog.SnapshotAsync(cancellationToken));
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

            session = session with { SkippedEntryId = request.SkippedEntryId };
        }

        if (target.Type == "current")
            return queue.Current is null ? throw new ApiException(ApiErrors.MissingEntry) : session;

        if (target.Type == "previous")
        {
            if (queue.Previous is null || queue.Current is null)
                throw new ApiException(ApiErrors.MissingEntry);

            return session with
            {
                Queue = queue with
                {
                    Current = queue.Previous with { Explicit = false, Category = null },
                    Previous = null,
                    Upcoming = [queue.Current, .. queue.Upcoming]
                }
            };
        }

        if (target.Type == "list" && target.ListId != "youtube")
            return await StartCollectionAsync(owner, session, target.ListId!, cancellationToken);

        var snapshot = await musicCatalog.SnapshotAsync(cancellationToken);
        Track[] scrolled = [];
        var start = target.Type == "wave" || target.Type == "track" && queue.Current is null
            && catalog.Find(owner, target.TrackId!)?.Kind is TrackKinds.Music or TrackKinds.Mix;
        if (target.Type == "list")
            session = StartPlaylist(session);
        else if (!start)
        {
            var selected = target.Type == "entry"
                ? SelectEntry(queue, request)
                : EntryFactory.Create(await TrackForPreparationAsync(owner, target.TrackId!, cancellationToken),
                    "manual", request.SourceId);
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
                    && (item.Origin != "wave" || item.Pinned || !playing.SameRecording(Candidate(item.Track), snapshot)))
                    .ToArray();
            }

            selected = selected with { Explicit = request.AdvanceCount is null, Category = null };
            queue = queue with { Current = selected, Previous = queue.Current, Upcoming = remaining };
            session = session with { Queue = queue };
            if (!queue.WaveActive)
                return session;
        }

        if (target.MoodId is not null && target.MoodId != session.MoodId)
            session = session with { MoodSince = clock.GetUtcNow() };

        var preferences = await LoadPreferencesAsync(owner, session, snapshot, request.LikedTrackIds,
            request.SkippedEntryId is null ? null : session.Queue.Previous?.Track, cancellationToken);
        var rotation = session.Rotation.Update(preferences.Directions.Select(seed => seed.Key));
        if (rotation != session.Rotation)
        {
            // Черновик не меняет радио. После сохранения оставляем выданную очередь и заменяем запас.
            session = session with { Rotation = rotation, Discovery = null, Pool = [] };
        }

        if (start)
            session = await StartAsync(owner, session, request, preferences, cancellationToken);

        // При планировании учитываем категорию до реакции на песню. Подготовка не записывает прослушивание.
        var current = session.Queue.Current!;
        if (current is { Origin: "wave", Explicit: false, Pinned: false })
        {
            current = current with { Category = preferences.Profile.Category(Candidate(current.Track)) };
            session = session with { Queue = session.Queue with { Current = current } };
        }

        return await FillAsync(owner, session, preferences, start || target.Type == "list",
            preloaded, scrolled, cancellationToken);
    }

    internal async Task<PlaybackSession> RefreshAsync(
        PlaybackOwner owner, PlaybackSession session, string[]? likes, CancellationToken cancellationToken)
    {
        var snapshot = await musicCatalog.SnapshotAsync(cancellationToken);
        var preferences = await LoadPreferencesAsync(owner, session, snapshot, likes, null, cancellationToken);
        var plan = session with
        {
            Rotation = session.Rotation.Update(preferences.Directions.Select(seed => seed.Key)),
            Discovery = null
        };

        return await FillAsync(owner, plan, preferences, false, false, [],
            cancellationToken, refreshing: true);
    }

    private async Task<WavePreferences> LoadPreferencesAsync(
        PlaybackOwner owner, PlaybackSession session, CatalogSnapshot snapshot, string[]? likedIds, Track? skipped,
        CancellationToken cancellationToken)
    {
        var history = await plays.WaveHistoryAsync(owner, cancellationToken);
        if (session.SkippedEntryId is { } skippedEntryId)
        {
            // В плане учитываем пропуск сразу, в историю пишем только после подтверждения перехода.
            foreach (var row in history.Where(row => row.EntryId == skippedEntryId))
                row.Skipped = true;
        }

        var feedback = owner.Guest ? session.GuestFeedback : await database.WaveFeedback.AsNoTracking()
            .Where(row => row.UserId == owner.Id).ToArrayAsync(cancellationToken);
        ResolveHistoryKinds(owner, history);
        var (liked, importedLikes) = owner.Guest
            ? ((likedIds ?? []).Select(id => catalog.Find(owner, id)).OfType<Track>().ToArray(), Array.Empty<Track>())
            : await collection.GetLikesAsync(owner.Id, cancellationToken);
        var likes = owner.Guest ? likedIds ?? [] : liked.Select(track => track.TrackId).ToArray();
        var imported = owner.Guest
            ? ImportedPreferences.Empty
            : await imports.GetPreferencesAsync(owner.Id, cancellationToken);
        var hints = imported.Hints.Where(track => track.Kind is TrackKinds.Music or TrackKinds.Mix)
            .Select(Candidate).ToArray();
        var taste = owner.Guest ? null : await LoadTasteAsync(owner, cancellationToken);
        var examples = taste?.Examples ?? [];
        var answers = taste?.Answers ?? [];
        var signals = examples.Select(item => new WaveTaste(Candidate(item.Track), true, item.Kind == "artist"))
            .Concat(answers.Where(item => item.Answer is "like" or "less_similar")
                .Select(item => new WaveTaste(Candidate(item.Track), item.Answer == "like"))).ToArray();
        var library = liked.Concat(session.Recent.Reverse()).Concat(history.DistinctBy(row => row.TrackId)
            .Select(FromHistory)).Concat(imported.HistoryTracks).DistinctBy(track => track.TrackId).ToArray();

        // После разрешения аудио YouTube может вернуть другие название и канал для того же ID.
        var original = session.Plays.Where(play => play.CatalogRecording is not null)
            .Select(play => new WaveCandidate(play.TrackId, play.CatalogRecording!.Artist, TrackKinds.Music,
                Recording: play.CatalogRecording));
        var profile = new WaveProfile(history, feedback, likes, skipped is null ? [] : [Candidate(skipped)], clock.GetUtcNow(),
            library.Concat(session.Pool).Select(Candidate).Concat(original).Concat(signals.Select(item => item.Track)), signals,
            session.Queue.WaveMode, session.ModeSince, PlaySignals.MoodSince(history, session.MoodSince), random,
            imports: imported.History.Length > 0 ? imported.History : null, hints: hints, catalog: snapshot);
        var connected = connections.Find(owner) is not null;
        var favorites = library
            .Where(track => profile.Preference(track.TrackId) > 0 || profile.Category(Candidate(track)) != WaveCategories.New)
            .Where(track => connected || !IsYandex(track.TrackId))
            .Where(track => track.Kind is TrackKinds.Music or TrackKinds.Mix && profile.Allows(Candidate(track)))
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
        if (directions.Length == 0 && favorites.Length == 0)
            directions = ImportDirections(imported, importedLikes, profile, connected);

        return new WavePreferences(profile, favorites, directions, Unreported(session, history, profile));
    }

    private static WaveSeed[] ImportDirections(
        ImportedPreferences imported, Track[] importedLikes, WaveProfile profile, bool connected)
    {
        // Без примеров и доступных любимых песен ищем похожую музыку. Если площадка
        // отключена, по имени исполнителя можно найти публикации на другой площадке.
        return importedLikes
            .Concat(imported.HistoryTracks.Where(track => profile.Preference(track.TrackId) > 0))
            .Concat(imported.Hints.Where(track => profile.TasteScore(Candidate(track)) > 0))
            .Where(track => track.Kind is TrackKinds.Music or TrackKinds.Mix)
            .Where(track => profile.Allows(Candidate(track)) && profile.TrackTaste(Candidate(track)) != false)
            .Where(track => !string.IsNullOrWhiteSpace(track.Artist))
            .DistinctBy(track => WaveCandidate.NormalizeArtist(track.Artist), StringComparer.OrdinalIgnoreCase)
            .Take(InitialDirections)
            .Select(track => new WaveSeed(track, ArtistOnly: !connected && IsYandex(track.TrackId))).ToArray();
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
        PlaybackOwner owner, PlaybackSession session, PrepareRequest request, WavePreferences preferences,
        CancellationToken cancellationToken)
    {
        var (profile, favorites, directions, recent) = preferences;
        var queue = session.Queue;
        var manual = queue.Upcoming.Where(item => item.Origin == "manual").ToArray();
        var reserved = manual.Select(item => Candidate(item.Track)).ToArray();
        if (queue.Current is not null)
            recent = [.. recent, Candidate(queue.Current.Track)];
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
        {
            if (IsYandex(chosen))
                connections.Require(owner);

            first = favorites.Concat(directions.Select(seed => seed.Track)).FirstOrDefault(track => track.TrackId == chosen)
                ?? await TrackForPreparationAsync(owner, chosen, cancellationToken);
        }
        else if (automatic)
            first = AutomaticStarter(favorites, seeds.Where(seed => !seed.ArtistOnly).Select(seed => seed.Track),
                profile, reserved, recent, queue.Current?.Track.TrackId);

        var references = seeds.Select(seed => Candidate(seed.Track)).ToArray();
        var favorite = favorites.FirstOrDefault(track => !profile.Protected(Candidate(track))
            && !recent.Any(item => Candidate(track).SameRecording(item, profile.Catalog)));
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

        // Выбор песни для радио не обязывает начинать с неё. Для старта действует тот же режим,
        // что и для продолжения. Сам пример и его копии оставляем запасным вариантом.
        if (automatic && favorite is not null)
        {
            var omitted = reserved.Concat(references).ToArray();
            var id = profile.Pick(Sources(pool, favorites), recent, [], 1, omitted).FirstOrDefault();
            first = pool.Concat(favorites).FirstOrDefault(track => track.TrackId == id) ?? first;
        }
        else if (first is null || seeds.Length > 0)
        {
            var discovery = pool.OrderByDescending(track => profile.TasteScore(Candidate(track))).FirstOrDefault(track =>
            {
                var candidate = Candidate(track);
                return profile.Allows(candidate) && !profile.Protected(candidate)
                    && !reserved.Any(item => candidate.SameRecording(item, profile.Catalog))
                    && !recent.Any(item => candidate.SameRecording(item, profile.Catalog))
                    && (seeds.Length == 0 || profile.TrackTaste(candidate) != true
                        && !references.Any(item => candidate.SameRecording(item, profile.Catalog)));
            });
            first = discovery ?? first;
        }
        if (first is null && automatic)
        {
            var choices = pool.Concat(favorites).Concat(WaveCatalog.Reserve).DistinctBy(track => track.TrackId).ToArray();
            var id = profile.Pick([new WaveRanking(1, choices.Select(Candidate).ToArray())],
                recent, [], 1, reserved, relax: true).FirstOrDefault();
            first = choices.FirstOrDefault(track => track.TrackId == id);
        }
        if (first is null)
            throw new ApiException(ApiErrors.EmptyWave);

        var current = EntryFactory.Create(first, target.Type == "wave" ? "wave" : "manual", request.SourceId)
            with { Explicit = target.TrackId is not null };

        return session with
        {
            Queue = new PlaybackQueue(queue.Revision, current, queue.Current, manual, true, WaveMode: queue.WaveMode),
            Pool = pool,
            Rotation = rotation,
            Omitted = [],
            Scrolled = [],
            MoodId = mood,
            RefreshedAt = clock.GetUtcNow()
        };
    }

    private static Track? AutomaticStarter(
        Track[] favorites, IEnumerable<Track> seeds, WaveProfile profile, WaveCandidate[] reserved, WaveCandidate[] recent,
        string? currentId)
    {
        var starters = WaveCatalog.Playlist.Where(track => track.Kind == TrackKinds.Music).Shuffle()
            .OrderByDescending(track => profile.TasteScore(Candidate(track)));
        var options = favorites.Concat(seeds).Concat(starters).Concat(WaveCatalog.Reserve)
            .Where(track => track.TrackId != currentId && profile.Allows(Candidate(track))
                && !profile.Protected(Candidate(track))
                && !reserved.Any(item => Candidate(track).SameRecording(item, profile.Catalog))
                && !recent.Any(item => Candidate(track).SameRecording(item, profile.Catalog)));

        return options.FirstOrDefault();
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
        PlaybackOwner owner, PlaybackSession session, WavePreferences preferences,
        bool start, bool preloaded, Track[] scrolled, CancellationToken cancellationToken, bool refreshing = false)
    {
        var (profile, favorites, directions, recent) = preferences;
        var queue = session.Queue;
        var current = queue.Current!.Track;

        // При обновлении освобождаем только автоматические позиции, сохраняя порядок остальных.
        var slots = queue.Upcoming.Select(item => item.Origin == "wave" && !item.Pinned
                && (refreshing || profile.Catalog.Hidden(item.Track.TrackId)) ? null : item)
            .ToArray();
        var remaining = Math.Max(0, Ahead - slots.Count(item => item is { Origin: "wave" or "list" }));
        var hasUpcoming = slots.Any(item => item is not null);
        var planned = slots.Select(item => item is null
                ? null
                : Candidate(item.Track) with { Manual = item.Origin != "wave" || item.Pinned })
            .Prepend(Candidate(current) with { Manual = refreshing || queue.Current.Category is null }).ToArray();

        // После перезапуска запас сохраняется в БД, а подключение к Яндексу может отсутствовать.
        var pool = connections.Find(owner) is null
            ? session.Pool.Where(track => !IsYandex(track.TrackId)).ToArray()
            : session.Pool;
        var omitted = session.Scrolled.Concat(scrolled).Concat(session.Omitted).Select(Candidate).ToArray();
        var used = recent.Concat(planned.OfType<WaveCandidate>()).Concat(omitted).ToArray();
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
                || !hasUpcoming && available == 0 && CountAvailable(WaveCatalog.Reserve, used, profile) == 0))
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
        var sources = Sources(pool, favorites);
        var selected = profile.Pick(sources, recent, planned, remaining, omitted);
        var reserve = new WaveRanking(0.2, WaveCatalog.Reserve.Select(Candidate).ToArray());
        if (selected.Length < remaining)
        {
            var pending = FillSlots(planned, selected.Select(id => Candidate(byId[id]))).ToArray();
            var fallback = profile.Pick([reserve], recent, pending, remaining - selected.Length, omitted);
            selected = [.. selected, .. fallback];
        }

        // Сначала возвращаем старые пролистанные без звука. Ручные удаления всегда сохраняем.
        if (selected.Length == 0 && !hasUpcoming)
        {
            var all = sources.Append(reserve);
            for (var offset = 1; selected.Length == 0 && offset <= session.Scrolled.Length; offset++)
                selected = profile.Pick(all, recent, planned, remaining, omitted[offset..]);

            if (selected.Length == 0)
                selected = profile.Pick(all, recent, planned, 1, omitted, relax: true);
        }

        var additions = selected.Select(id => EntryFactory.Create(byId[id], "wave")
            with { Category = profile.Category(Candidate(byId[id])) });
        var upcoming = FillSlots(slots, additions).OfType<Entry>().ToArray();

        return session with
        {
            Queue = queue with
            {
                Upcoming = upcoming,
                WaveExhausted = upcoming.Length == 0
            },
            Pool = pool,
            Rotation = rotation,
            Scrolled = session.Scrolled.Concat(scrolled).TakeLast(PlaybackSession.RecentLimit).ToArray(),
            Discovery = discovery
        };
    }

    private static IEnumerable<T?> FillSlots<T>(IEnumerable<T?> slots, IEnumerable<T> additions) where T : class
    {
        using var next = additions.GetEnumerator();
        foreach (var slot in slots)
            yield return slot ?? (next.MoveNext() ? next.Current : null);

        while (next.MoveNext())
            yield return next.Current;
    }

    private static WaveRanking[] Sources(Track[] pool, Track[] favorites) =>
        [new(2, pool.Select(Candidate).ToArray()), new(1, favorites.Select(Candidate).ToArray())];

    private static WaveCandidate[] Unreported(PlaybackSession session, Listening[] history, WaveProfile profile)
    {
        // У песни может быть старое прослушивание, пока отчёт о новом включении ещё в пути.
        // До отчёта исключаем её из подбора, но не продвигаем интервал для других записей.
        var entries = session.Plays.Select(play => play.EntryId).ToHashSet();
        foreach (var row in history)
        {
            if (entries.Count == 0)
                break;

            if (row.EntryId is not null)
                entries.Remove(row.EntryId);
        }

        var pending = session.Plays.Where(play => entries.Contains(play.EntryId)).ToArray();
        var tracks = pending.Select(play => play.TrackId).ToHashSet();
        var recent = session.Recent.Select(Candidate).Where(track => tracks.Contains(track.TrackId) || !profile.HasPlayed(track));

        return pending.Select(play => play.PendingTrack).OfType<Track>().Select(Candidate).Concat(recent).ToArray();
    }

    private async Task<PlaybackSession> StartCollectionAsync(
        PlaybackOwner owner, PlaybackSession session, string listId, CancellationToken cancellationToken)
    {
        if (owner.Guest)
            throw new ApiException(ApiErrors.Unauthorized);

        var tracks = listId switch
        {
            "likes" => (await collection.GetLikesAsync(owner.Id, cancellationToken)).Tracks,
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
                queue.Current, [.. rest, .. manual], WaveMode: queue.WaveMode),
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
        var list = WaveCatalog.Playlist.Select(track => EntryFactory.Create(track, "list")).ToArray();
        var manual = queue.Upcoming.Where(entry => entry.Origin == "manual");

        return session with
        {
            Queue = new PlaybackQueue(queue.Revision, list[0], queue.Current, [.. manual, .. list.Skip(1)], true,
                WaveMode: queue.WaveMode),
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
                    || target.ListId is { } key && (CollectionFactory.IsYandexAlbum(key)
                        || key.StartsWith("yt_", StringComparison.Ordinal) && YouTubeSearch.IsAlbumId(key[3..])),
            { Type: "entry", EntryId: { Length: > 0 }, MoodId: null, ListId: null } =>
                target.TrackId is null || !request.Preload && request.AdvanceCount is null,
            { Type: "previous", MoodId: null, EntryId: null, ListId: null } => true,
            { Type: "current", TrackId: null, MoodId: null, EntryId: null, ListId: null } => true,
            _ => false
        };
        if (!valid || request.SourceId is not null && target.TrackId is null)
            throw new ApiException(ApiErrors.InvalidRequest);

        if (target.TrackId is not null)
            EntryFactory.ValidateTrack(target.TrackId, request.SourceId);
    }

    internal async Task<Track> TrackForPreparationAsync(PlaybackOwner owner, string id, CancellationToken cancellationToken)
    {
        if (catalog.Find(owner, id) is { } cached)
            return cached;

        // У записи из истории кэш поиска уже мог истечь. Её версию нужно узнать до пополнения волны.
        var previous = owner.Guest
            ? plays.GuestRows(owner).LastOrDefault(row => row.TrackId == id)
            : await database.Listenings.AsNoTracking().Where(row => row.UserId == owner.Id && row.TrackId == id)
                .OrderByDescending(row => row.StartedAt).FirstOrDefaultAsync(cancellationToken);

        return previous is null ? Create(id, "", "", TimeSpan.Zero, TrackKinds.Uncertain) : FromHistory(previous);
    }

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
            if (profile.Allows(track) && !profile.Protected(track)
                && !available.Any(item => track.SameRecording(item, profile.Catalog)))
                available.Add(track);
        }

        // Между двумя песнями одного артиста нужен другой исполнитель. Заранее запрашиваем
        // новое радио, если оставшиеся треки трудно чередовать.
        var largest = available.GroupBy(track => track.ArtistKey, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.Count()).DefaultIfEmpty().Max();
        return Math.Min(available.Count, 2 * (available.Count - largest) + 1);
    }
}
