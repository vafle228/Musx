using System.Threading.RateLimiting;
using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Api.Mappers;
using Musx.Api.Models;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Api.Services.Interfaces;
using Musx.Core.Playback;
using Musx.Infrastructure.Providers.Yandex.Exceptions;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using Musx.Infrastructure.Providers.YouTube.Interfaces;
using Musx.Infrastructure.Providers.YouTube.Models;

namespace Musx.Api.Services;

public sealed class SearchService
{
    public const string LimiterKey = "search";
    private static readonly TimeSpan SearchTimeout = TimeSpan.FromSeconds(30);

    private readonly ConcurrencyLimiter limiter;
    private readonly IYouTubeSearch search;
    private readonly IYouTubeResolver resolver;
    private readonly WaveCatalog catalog;
    private readonly YandexConnections connections;
    private readonly IMusicCatalog musicCatalog;
    private readonly TimeProvider clock;

    public SearchService(
        [FromKeyedServices(LimiterKey)] ConcurrencyLimiter limiter,
        IYouTubeSearch search,
        IYouTubeResolver resolver,
        WaveCatalog catalog,
        YandexConnections connections,
        IMusicCatalog musicCatalog,
        TimeProvider clock)
    {
        this.limiter = limiter;
        this.search = search;
        this.resolver = resolver;
        this.catalog = catalog;
        this.connections = connections;
        this.musicCatalog = musicCatalog;
        this.clock = clock;
    }

    public async Task<SearchPage> SearchAsync(
        PlaybackOwner owner, SearchRequest request, CancellationToken cancellationToken)
    {
        var query = request.Query.Trim();
        if (query.Contains('\0') || request.Provider is not (null or "youtube" or "yandex")
            || request.PreferredProvider is not (null or "youtube" or "yandex"))
            throw new ApiException(ApiErrors.InvalidRequest);

        var id = TrackLink.GetTrackId(query);
        if (id is null)
            return await RunAsync(ct => SearchTextAsync(owner, request, query, ct, cancellationToken), cancellationToken);

        if (request.Provider is not null && TrackFactory.IsYandex(id) != (request.Provider == "yandex"))
            throw new ApiException(ApiErrors.InvalidSource);

        // Доступ по ссылке не подтверждает публичность и не меняет выбор публикации.
        var track = await RunAsync(ct => ResolveAsync(owner, id, ct), cancellationToken);
        if (TrackFactory.IsYandex(id))
            catalog.Remember(owner, [track]);

        return new SearchPage([track], connections.Find(owner) is not null);
    }

    private async Task<SearchPage> SearchTextAsync(PlaybackOwner owner, SearchRequest request, string query,
        CancellationToken timeout, CancellationToken cancellationToken)
    {
        var yandexConnected = connections.Find(owner) is not null;
        var catalogTask = musicCatalog.SearchAsync(query, request.Limit, request.Provider, yandexConnected, timeout);
        var disconnected = request.Provider == "yandex" && !yandexConnected;
        var sourcesTask = disconnected
            ? Task.FromResult<(Track[] Tracks, bool Partial)>(([], false))
            : catalog.SearchAsync(owner, query, request.Limit, request.Provider, null, timeout);

        Track[] tracks;
        bool partial;
        try
        {
            await Task.WhenAll(catalogTask, sourcesTask);
            (tracks, partial) = await sourcesTask;
        }
        catch (Exception exception) when (exception is YouTubeException or YandexMusicException { Unauthorized: false }
            or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!catalogTask.IsCompletedSuccessfully || await catalogTask is null)
                throw;

            tracks = [];
            partial = true;
        }

        var hits = await catalogTask;
        if (disconnected && hits is not { Length: > 0 })
            throw new ApiException(ApiErrors.YandexNotConnected);

        // Запреты и закрытия могли измениться за время запроса к площадке даже при таймауте текстового поиска.
        var snapshot = await musicCatalog.SnapshotAsync(cancellationToken);
        var matches = tracks.Concat((hits ?? []).Select(hit => hit.Track)).ToArray();
        var members = matches.Select(track => track.TrackId).Where(id => snapshot.Group(id) is not null)
            .SelectMany(snapshot.Members).Distinct().ToArray();
        var related = members.Length == 0 ? [] : await musicCatalog.PublicationsAsync(members, cancellationToken);
        var known = related.ToDictionary(track => track.TrackId);
        var changed = tracks.Where(track => known.TryGetValue(track.TrackId, out var previous)
            && MusicCatalog.Changed(previous, track));
        snapshot = snapshot.WithSuspended(changed.Select(track => track.TrackId));

        var connected = connections.Find(owner) is not null;
        var page = SearchPageFactory.Group(request, tracks, hits ?? [], related, snapshot, connected, partial);
        catalog.Remember(owner, page.Items.Concat(page.Variants?.Values.SelectMany(items => items) ?? [])
            .Where(track => track.Sources[0].Available));

        return page;
    }

    public Task<Track[]> GetAlternativesAsync(PlaybackOwner owner, string trackId, CancellationToken cancellationToken)
    {
        if (!TrackFactory.IsValidId(trackId))
            throw new ApiException(ApiErrors.InvalidRequest);

        return RunAsync(ct => LoadAlternativesAsync(owner, trackId, ct), cancellationToken);
    }

    private async Task<Track[]> LoadAlternativesAsync(PlaybackOwner owner, string trackId, CancellationToken cancellationToken)
    {
        var snapshot = await musicCatalog.SnapshotAsync(cancellationToken);
        if (snapshot.Group(trackId) is null || snapshot.Hidden(trackId))
            return [];

        var connected = connections.Find(owner) is not null;
        var ids = snapshot.Members(trackId).Where(id => id != trackId && !snapshot.Hidden(id)
            && (connected || !TrackFactory.IsYandex(id)));
        var alternatives = await musicCatalog.PublicationsAsync(ids, cancellationToken);
        var available = alternatives.Where(track => track.Sources[0].Available).ToArray();
        catalog.Remember(owner, available);

        return available;
    }

    internal async Task<Track> LookupAsync(PlaybackOwner owner, string id, CancellationToken cancellationToken) =>
        catalog.Find(owner, id) ?? await RunAsync(ct => ResolveAsync(owner, id, ct), cancellationToken);

    // Даже если в поле знакомства вставили ссылку, для него запрашиваем только метаданные поиска.
    internal async Task<Track[]> SearchMetadataAsync(
        PlaybackOwner owner, string query, int limit, CancellationToken cancellationToken) =>
        (await RunAsync(ct => catalog.SearchAsync(owner, query, limit, null, null, ct), cancellationToken)).Tracks;

    private async Task<Track> ResolveAsync(PlaybackOwner owner, string id, CancellationToken cancellationToken)
    {
        if (!TrackFactory.IsYandex(id))
            return TrackFactory.Create(id, await resolver.ResolveAsync(id, cancellationToken));

        var track = await connections.Require(owner).RequestAsync(
            client => client.GetAsync(id[TrackFactory.YandexPrefix.Length..], cancellationToken));

        return TrackFactory.Create(track);
    }

    public async Task<YouTubeAlbum> GetAlbumAsync(string id, CancellationToken cancellationToken)
    {
        var observedAt = clock.GetUtcNow();
        var album = await RunAsync(ct => search.GetAlbumAsync(id, ct), cancellationToken, album: true);
        if (album.Public)
        {
            var tracks = album.Tracks.Where(item => item.Public && item.Kind is TrackKinds.Music or TrackKinds.Mix);
            musicCatalog.ObservePublic(tracks.Select(TrackFactory.Create), observedAt);
        }

        return album;
    }

    private async Task<T> RunAsync<T>(
        Func<CancellationToken, Task<T>> load, CancellationToken cancellationToken, bool album = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var lease = limiter.AttemptAcquire();
        if (!lease.IsAcquired)
            throw new ApiException(ApiErrors.RateLimited);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SearchTimeout);
        try
        {
            var result = await load(timeout.Token);
            cancellationToken.ThrowIfCancellationRequested();

            return result;
        }
        catch (YouTubeException exception)
        {
            var error = exception.Code switch
            {
                YouTubeErrorCode.AlbumTooLong => ApiErrors.AlbumTooLong,
                YouTubeErrorCode.AudioUnavailable when album => ApiErrors.AlbumUnavailable,
                YouTubeErrorCode.AudioUnavailable or YouTubeErrorCode.InvalidAudioStream => ApiErrors.TrackUnavailable,
                _ => ApiErrors.ProviderUnavailable
            };

            throw new ApiException(error, exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ApiException(ApiErrors.ProviderUnavailable, exception);
        }
    }
}
