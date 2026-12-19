using Microsoft.Extensions.Caching.Memory;
using Musx.Api.Exceptions;
using Musx.Api.Models;
using Musx.Api.Models.Responses;
using Musx.Core.Playback;
using static Musx.Api.Factories.TrackFactory;

namespace Musx.Api.Services;

public sealed class TasteCatalog
{
    private const int SearchLimit = 20;
    private const int DiscoveryInterval = 3;
    private const int PoolLimit = 3;
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

    private readonly SearchService search;
    private readonly WaveCatalog catalog;
    private readonly YandexConnections connections;
    private readonly IMemoryCache cache;

    public TasteCatalog(SearchService search, WaveCatalog catalog, YandexConnections connections, IMemoryCache cache)
    {
        this.search = search;
        this.catalog = catalog;
        this.connections = connections;
        this.cache = cache;
    }

    public async Task<SearchPage> SearchAsync(Guid userId, string query, CancellationToken cancellationToken)
    {
        query = query.Trim();
        if (query.Contains('\0'))
            throw new ApiException(ApiErrors.InvalidRequest);

        var owner = new PlaybackOwner(userId);
        var sessionId = connections.Find(owner)?.Id;
        var items = WaveCatalog.Reserve;
        if (query.Length > 0)
        {
            var tracks = await search.SearchMetadataAsync(owner, query, SearchLimit, cancellationToken);
            var results = new List<Track>();
            foreach (var track in tracks.Where(HasCover))
            {
                if (results.Select(Candidate).Any(Candidate(track).SameRecording))
                    continue;

                results.Add(track);
                if (results.Count == SearchLimit)
                    break;
            }

            items = results.ToArray();
        }

        // Обычный поиск и радио могут вернуть для того же ID другой канал или тип записи.
        foreach (var item in items)
            cache.Set(ExampleKey(userId, sessionId, item.TrackId), item, CacheLifetime);

        return new SearchPage(items, connections.Find(owner) is not null);
    }

    internal Track GetExample(Guid userId, string trackId)
    {
        Guid? sessionId = IsYandex(trackId) ? connections.Require(new PlaybackOwner(userId)).Id : null;

        return cache.Get<Track>(ExampleKey(userId, sessionId, trackId))
            ?? WaveCatalog.Reserve.FirstOrDefault(item => item.TrackId == trackId)
            ?? throw new ApiException(ApiErrors.ExampleExpired);
    }

    private static (Type, Guid, Guid?, string) ExampleKey(Guid userId, Guid? sessionId, string trackId) =>
        (typeof(TasteCatalog), userId, IsYandex(trackId) ? sessionId : null, trackId);

    internal async Task<Track?> NextAsync(Guid userId, TasteSelection draft, CancellationToken cancellationToken)
    {
        var owner = new PlaybackOwner(userId);
        var sessionId = connections.Find(owner)?.Id;
        var shown = draft.Examples.Select(item => Candidate(item.Track))
            .Concat(draft.Answers.Select(item => Candidate(item.Track))).ToArray();
        var rejected = draft.Answers.Where(item => item.Answer == "less_similar")
            .Select(item => Candidate(item.Track)).ToArray();
        var declined = rejected.Select(track => track.ArtistKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var count = draft.Answers.Length;
        var unknown = count >= 2 && draft.Answers.TakeLast(2).All(item => item.Answer == "unknown");
        var discover = !unknown && (count + 1) % DiscoveryInterval == 0;
        var seeds = Seeds(draft, discover).Where(item => sessionId.HasValue || !IsYandex(item.Seed.TrackId));

        foreach (var (slot, seed) in seeds.DistinctBy(item => item.Seed.TrackId).Take(PoolLimit))
        {
            var station = new WaveSeed(seed, rejected.Any(Candidate(seed).SameRecording));
            var pool = await LoadAsync(owner, sessionId, slot, station, cancellationToken);
            var card = Pick(pool, shown, declined, seed, discover);
            if (card is not null)
                return cache.Set(ExampleKey(userId, sessionId, card.TrackId), card, CacheLifetime);
        }

        return Pick(WaveCatalog.Reserve, shown, declined, draft.Examples.FirstOrDefault()?.Track, discover);
    }

    private static IEnumerable<(int Slot, Track Seed)> Seeds(TasteSelection draft, bool discover)
    {
        // Чередуем исходные направления. Каждый третий раз расширяем подбор по последней понравившейся песне.
        var like = draft.Answers.LastOrDefault(item => item.Answer == "like");
        if (discover && like is not null)
            yield return (draft.Examples.Length, like.Track);

        for (var i = 0; i < draft.Examples.Length; i++)
        {
            var slot = (draft.Answers.Length + i) % draft.Examples.Length;
            yield return (slot, draft.Examples[slot].Track);
        }

        if (!discover && like is not null)
            yield return (draft.Examples.Length, like.Track);
    }

    private async Task<Track[]> LoadAsync(
        PlaybackOwner owner, Guid? sessionId, int slot, WaveSeed seed, CancellationToken cancellationToken)
    {
        // До трёх выдач на аккаунт. При смене примера или подключения Яндекса устаревшую выдачу не используем.
        var key = (typeof(TasteCatalog), owner, slot % PoolLimit);
        var cached = cache.Get<(Guid? SessionId, string SeedId, Track[] Pool)>(key);
        if (cached.SessionId == sessionId && cached.SeedId == seed.Key)
            return cached.Pool;

        var pool = await catalog.DiscoverMetadataAsync(owner, null, seed, cancellationToken);
        cache.Set(key, (sessionId, seed.Key, pool), pool.Length == 0 ? RetryDelay : CacheLifetime);

        return pool;
    }

    private static Track? Pick(
        Track[] pool, WaveCandidate[] shown, HashSet<string> declined, Track? seed, bool discover)
    {
        var artist = seed is null ? null : WaveCandidate.NormalizeArtist(seed.Artist);
        return pool.Where(track => track.Kind == TrackKinds.Music && HasCover(track))
            .Where(track => !shown.Any(Candidate(track).SameRecording))
            .OrderBy(track => declined.Contains(WaveCandidate.NormalizeArtist(track.Artist)))
            .ThenByDescending(track => discover != string.Equals(artist,
                WaveCandidate.NormalizeArtist(track.Artist), StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();
    }

    private static bool HasCover(Track track) => track.Kind is TrackKinds.Music or TrackKinds.Mix
        && (!IsYandex(track.TrackId) || !string.IsNullOrWhiteSpace(track.CoverUrl));
}
