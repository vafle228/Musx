using System.Threading.RateLimiting;
using Microsoft.Extensions.Caching.Memory;
using Musx.Api.Exceptions;
using Musx.Api.Models;
using Musx.Api.Models.Responses;
using Musx.Api.Services.Interfaces;
using Musx.Core.Playback;
using Musx.Infrastructure.Providers.Yandex.Exceptions;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using Musx.Infrastructure.Providers.YouTube.Interfaces;
using static Musx.Api.Factories.TrackFactory;

namespace Musx.Api.Services;

public sealed class WaveCatalog
{
    private const int RadioLimit = 30;
    private const int ParallelRadios = 2;
    private static readonly TimeSpan DiscoveryTimeout = TimeSpan.FromSeconds(10);

    // Проверенные записи из «Слушать на YouTube» в порядке подборки и запас на случай сбоя радио.
    internal static readonly Track[] Playlist =
    [
        Create("11aucq-07hU", "Ёлка, Династия, Хлопушки (мэшап)", "dayblo", TimeSpan.FromSeconds(159), TrackKinds.Music),
        Create("jPQ2TD7DK1w", "Timeflies - Undress Rehearsal (Audio)", "TImeflies4850", TimeSpan.FromSeconds(215), TrackKinds.Music),
        Create("OWDcn7hl16A", "Aiobahn +81 feat. DEMONDICE - DEMON'S SHOT", "Aiobahn", TimeSpan.FromSeconds(262), TrackKinds.Music),
        Create("e1xCOsgWG0M", "DECO*27 - ヴァンパイア feat. 初音ミク", "DECO*27", TimeSpan.FromSeconds(180), TrackKinds.Music),
        Create("q89Eze8hYSE", "[FMV] Mili - world.execute(me);", "HuJK", TimeSpan.FromSeconds(212), TrackKinds.Music),
        Create("uhC9fC6YXfk", "Energized Gaming Music 2026", "Freeme Music", TimeSpan.FromSeconds(9660), TrackKinds.Mix)
    ];

    internal static readonly Track[] Reserve =
    [
        .. Playlist,
        Create("0QfZTKO-cpw", "Династия, я не танцую (мэшап)", "dayblo", TimeSpan.FromSeconds(97), TrackKinds.Music),
        Create("vqz8c4ZP3Wg", "Boris Brejcha at Grand Palais in Paris, France for Cercle", "Cercle", TimeSpan.FromSeconds(8028), TrackKinds.Mix),
        Create("cn4M-fH08XY", "[FMV] world.execute(me); - MILI", "땡닢", TimeSpan.FromSeconds(236), TrackKinds.Music)
    ];

    private static readonly Dictionary<string, string> Moods = new()
    {
        ["focus"] = "electronic focus music mix",
        ["upbeat"] = "upbeat indie pop official audio",
        ["evening"] = "melodic house DJ set Cercle",
        ["slow"] = "ambient music mix",
        ["night"] = "synthwave night drive mix",
        ["road"] = "road trip pop rock official music video"
    };

    private readonly YandexConnections connections;
    private readonly IMemoryCache cache;
    private readonly IYouTubeSearch search;
    private readonly IMusicCatalog musicCatalog;
    private readonly TimeProvider clock;
    private readonly ConcurrencyLimiter limiter;
    private readonly ILogger<WaveCatalog> logger;
    private readonly CancellationToken stopping;

    public WaveCatalog(
        IMemoryCache cache,
        YandexConnections connections,
        IYouTubeSearch search,
        IMusicCatalog musicCatalog,
        TimeProvider clock,
        [FromKeyedServices(SearchService.LimiterKey)] ConcurrencyLimiter limiter,
        ILogger<WaveCatalog> logger,
        IHostApplicationLifetime lifetime)
    {
        this.cache = cache;
        this.connections = connections;
        this.search = search;
        this.musicCatalog = musicCatalog;
        this.clock = clock;
        this.limiter = limiter;
        this.logger = logger;
        stopping = lifetime.ApplicationStopping;
    }

    internal void Remember(PlaybackOwner owner, IEnumerable<Track> tracks)
    {
        foreach (var track in tracks)
            cache.Set(CacheKey(owner, track.TrackId), track, TimeSpan.FromMinutes(30));
    }

    internal Track? Find(PlaybackOwner owner, string id)
    {
        if (IsYandex(id))
            connections.Require(owner);

        return cache.Get<Track>(CacheKey(owner, id)) ?? Reserve.FirstOrDefault(track => track.TrackId == id);
    }

    private static (Type, PlaybackOwner, string) CacheKey(PlaybackOwner owner, string id) =>
        (typeof(Track), IsYandex(id) ? owner : default, id);

    internal async Task<(Track[] Tracks, bool Partial)> SearchAsync(
        PlaybackOwner owner, string query, int limit, string? provider, string? seedId, CancellationToken cancellationToken)
    {
        var yandexId = seedId is not null && IsYandex(seedId) ? seedId[YandexPrefix.Length..] : null;
        var videoId = yandexId is null ? seedId : null;
        if (provider == "yandex")
            return (await SearchYandexAsync(connections.Require(owner), query, limit, yandexId, cancellationToken), false);

        var yandex = connections.Find(owner);
        if (provider == "youtube" || yandex is null || query.Length == 0 && videoId is not null)
            return (await SearchYouTubeAsync(query, limit, videoId, cancellationToken), false);

        if (query.Length == 0)
            return (await SearchYandexAsync(yandex, query, limit, yandexId, cancellationToken), false);

        var youtubeTask = SearchYouTubeAsync(query, limit, videoId, cancellationToken);
        var yandexTask = SearchYandexAsync(yandex, query, limit, yandexId, cancellationToken);
        try
        {
            await Task.WhenAll(youtubeTask, yandexTask);
        }
        catch (Exception exception) when (exception is YouTubeException or YandexMusicException or OperationCanceledException)
        {
            // Частичный результат допустим лишь для общего поиска. Явный выбор площадки не подменяем.
            if (youtubeTask.IsCompletedSuccessfully)
                return (await youtubeTask, true);
            if (yandexTask.IsCompletedSuccessfully)
                return (await yandexTask, true);

            throw;
        }

        return (Interleave(await youtubeTask, await yandexTask), false);
    }

    private async Task<Track[]> SearchYouTubeAsync(
        string query, int limit, string? radioId, CancellationToken cancellationToken)
    {
        var observedAt = clock.GetUtcNow();
        var results = radioId is null
            ? await search.SearchAsync(query, limit, cancellationToken)
            : await search.RadioAsync(radioId, limit, cancellationToken);

        var tracks = results.Where(item => item.Public).Select(Create).ToArray();
        musicCatalog.ObservePublic(tracks.Where(track => track.Kind is TrackKinds.Music or TrackKinds.Mix), observedAt);

        return tracks;
    }

    private async Task<Track[]> SearchYandexAsync(
        YandexSession session, string query, int limit, string? seedId, CancellationToken cancellationToken)
    {
        var observedAt = clock.GetUtcNow();
        var results = await session.RequestAsync(client => seedId is null
            ? client.SearchAsync(query, limit, cancellationToken)
            : client.SimilarAsync(seedId, limit, cancellationToken));

        var tracks = results.Select(Create).ToArray();
        musicCatalog.ObservePublic(tracks, observedAt);

        return tracks;
    }

    private static Track[] Interleave(Track[] youtube, Track[] yandex)
    {
        var tracks = new List<Track>(youtube.Length + yandex.Length);
        for (var i = 0; i < Math.Max(youtube.Length, yandex.Length); i++)
        {
            if (i < youtube.Length)
                tracks.Add(youtube[i]);
            if (i < yandex.Length)
                tracks.Add(yandex[i]);
        }

        return tracks.ToArray();
    }

    internal async Task<Track[]> DiscoverInBackgroundAsync(PlaybackOwner owner, string? moodId, WaveSeed seed)
    {
        try
        {
            return await DiscoverAsync(owner, moodId, seed, stopping);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            return [];
        }
        catch (Exception exception)
        {
            logger.LogWarning("Не удалось пополнить волну в фоне ({Type})", exception.GetType().Name);
            return [];
        }
    }

    internal async Task<Track[]> DiscoverAsync(
        PlaybackOwner owner, string? moodId, WaveSeed seed, CancellationToken cancellationToken)
    {
        var tracks = await DiscoverMetadataAsync(owner, moodId, seed, cancellationToken);
        Remember(owner, tracks);

        return tracks;
    }

    internal async Task<Track[][]> DiscoverDirectionsAsync(
        PlaybackOwner owner, WaveSeed[] seeds, CancellationToken cancellationToken)
    {
        // Все направления делят таймаут одного радио. При опоздании оставляем готовые выдачи.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(DiscoveryTimeout);
        var pools = seeds.Select(_ => Array.Empty<Track>()).ToArray();
        var options = new ParallelOptions { MaxDegreeOfParallelism = ParallelRadios, CancellationToken = timeout.Token };
        try
        {
            await Parallel.ForEachAsync(seeds.Index(), options, async (item, token) =>
            {
                pools[item.Index] = await DiscoverAsync(owner, null, item.Item, token);
            });
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return pools;
        }

        return pools;
    }

    internal async Task<Track[]> DiscoverMetadataAsync(
        PlaybackOwner owner, string? moodId, WaveSeed seed, CancellationToken cancellationToken)
    {
        if (moodId is not null && !Moods.ContainsKey(moodId))
            throw new ApiException(ApiErrors.InvalidRequest);

        using var lease = limiter.AttemptAcquire();
        if (!lease.IsAcquired)
            return [];

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(DiscoveryTimeout);
        try
        {
            var seedId = moodId is null ? seed.RadioId : null;
            var query = moodId is not null ? Moods[moodId] : seed.Artist;
            var (results, _) = await SearchAsync(owner, query, RadioLimit, null, seedId, timeout.Token);

            return results.Where(item => item.Kind is TrackKinds.Music or TrackKinds.Mix).ToArray();
        }
        catch (Exception exception) when (exception is YouTubeException or YandexMusicException)
        {
            // Сбой подбора не должен прерывать уже собранную очередь.
            return [];
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return [];
        }
    }
}
