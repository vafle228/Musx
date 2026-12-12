using System.Threading.RateLimiting;
using Microsoft.Extensions.Caching.Memory;
using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Api.Models.Responses;
using Musx.Core.Playback;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using Musx.Infrastructure.Providers.YouTube.Interfaces;
using static Musx.Api.Factories.TrackFactory;

namespace Musx.Api.Services;

public sealed class WaveCatalog
{
    private const int RadioLimit = 30;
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

    private readonly IMemoryCache cache;
    private readonly IYouTubeSearch search;
    private readonly ConcurrencyLimiter limiter;
    private readonly ILogger<WaveCatalog> logger;
    private readonly CancellationToken stopping;

    public WaveCatalog(
        IMemoryCache cache,
        IYouTubeSearch search,
        [FromKeyedServices(SearchService.LimiterKey)] ConcurrencyLimiter limiter,
        ILogger<WaveCatalog> logger,
        IHostApplicationLifetime lifetime)
    {
        this.cache = cache;
        this.search = search;
        this.limiter = limiter;
        this.logger = logger;
        stopping = lifetime.ApplicationStopping;
    }

    internal void Remember(IEnumerable<Track> tracks)
    {
        foreach (var track in tracks)
            cache.Set((typeof(Track), track.TrackId), track, TimeSpan.FromMinutes(30));
    }

    internal Track? Find(string id) =>
        cache.Get<Track>((typeof(Track), id)) ?? Reserve.FirstOrDefault(track => track.TrackId == id);

    internal async Task<Track[]> DiscoverInBackgroundAsync(string? moodId, string seed)
    {
        try
        {
            return await DiscoverAsync(moodId, seed, stopping);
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

    internal async Task<Track[]> DiscoverAsync(string? moodId, string? seed, CancellationToken cancellationToken)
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
            var results = moodId is null
                ? await search.RadioAsync(seed!, RadioLimit, timeout.Token)
                : await search.SearchAsync(Moods[moodId], RadioLimit, timeout.Token);

            return results.Where(item => item.Kind is TrackKinds.Music or TrackKinds.Mix)
                .Select(TrackFactory.Create).ToArray();
        }
        catch (YouTubeException)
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
