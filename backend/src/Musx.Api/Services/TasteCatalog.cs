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
            catalog.Remember(owner, items);
        }

        return new SearchPage(items, connections.Find(owner) is not null);
    }

    internal Track GetExample(Guid userId, string trackId)
    {
        var track = catalog.Find(new PlaybackOwner(userId), trackId);
        if (track is null || !HasCover(track))
            throw new ApiException(ApiErrors.ExampleExpired);

        return track;
    }

    internal async Task<Track?> NextAsync(Guid userId, TasteSelection draft, CancellationToken cancellationToken)
    {
        var owner = new PlaybackOwner(userId);
        var sessionId = connections.Find(owner)?.Id;
        var shown = draft.Examples.Select(item => Candidate(item.Track))
            .Concat(draft.Answers.Select(item => Candidate(item.Track))).ToArray();
        var count = draft.Answers.Length;
        var unknown = count >= 2 && draft.Answers.TakeLast(2).All(item => item.Answer == "unknown");
        var discover = !unknown && (count + 1) % DiscoveryInterval == 0;
        var seeds = Seeds(draft, discover).Where(item => sessionId.HasValue || !IsYandex(item.Seed.TrackId));

        foreach (var (slot, seed) in seeds.DistinctBy(item => item.Seed.TrackId))
        {
            var pool = await LoadAsync(owner, sessionId, slot, seed, cancellationToken);
            var card = Pick(pool, shown, seed, discover);
            if (card is not null)
                return card;
        }

        return Pick(WaveCatalog.Reserve, shown, draft.Examples[0].Track, discover);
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
        PlaybackOwner owner, Guid? sessionId, int slot, Track seed, CancellationToken cancellationToken)
    {
        // До трёх выдач на аккаунт. При смене примера или подключения Яндекса устаревшую выдачу не используем.
        var key = (typeof(TasteCatalog), owner, slot);
        var cached = cache.Get<(Guid? SessionId, string SeedId, Track[] Pool)>(key);
        if (cached.SessionId == sessionId && cached.SeedId == seed.TrackId)
            return cached.Pool;

        var pool = await catalog.DiscoverMetadataAsync(owner, null, seed, cancellationToken);
        cache.Set(key, (sessionId, seed.TrackId, pool), pool.Length == 0 ? RetryDelay : CacheLifetime);

        return pool;
    }

    private static Track? Pick(Track[] pool, WaveCandidate[] shown, Track seed, bool discover)
    {
        var artist = WaveCandidate.NormalizeArtist(seed.Artist);
        return pool.Where(track => track.Kind == TrackKinds.Music && HasCover(track))
            .Where(track => !shown.Any(Candidate(track).SameRecording))
            .OrderByDescending(track => discover != string.Equals(artist,
                WaveCandidate.NormalizeArtist(track.Artist), StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();
    }

    private static bool HasCover(Track track) => track.Kind is TrackKinds.Music or TrackKinds.Mix
        && (!IsYandex(track.TrackId) || !string.IsNullOrWhiteSpace(track.CoverUrl));
}
