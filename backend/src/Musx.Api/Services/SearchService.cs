using System.Threading.RateLimiting;
using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Api.Mappers;
using Musx.Api.Models;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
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

    public SearchService(
        [FromKeyedServices(LimiterKey)] ConcurrencyLimiter limiter,
        IYouTubeSearch search,
        IYouTubeResolver resolver,
        WaveCatalog catalog,
        YandexConnections connections)
    {
        this.limiter = limiter;
        this.search = search;
        this.resolver = resolver;
        this.catalog = catalog;
        this.connections = connections;
    }

    public async Task<SearchPage> SearchAsync(
        PlaybackOwner owner, SearchRequest request, CancellationToken cancellationToken)
    {
        var query = request.Query.Trim();
        if (query.Contains('\0') || request.Provider is not (null or "youtube" or "yandex"))
            throw new ApiException(ApiErrors.InvalidRequest);

        var id = TrackLink.GetTrackId(query);
        if (id is not null && request.Provider is not null && TrackFactory.IsYandex(id) != (request.Provider == "yandex"))
            throw new ApiException(ApiErrors.InvalidSource);

        var tracks = id is null
            ? await RunAsync(ct => catalog.SearchAsync(owner, query, request.Limit, request.Provider, null, ct), cancellationToken)
            : [await RunAsync(ct => ResolveAsync(owner, id, ct), cancellationToken)];

        if (id is null || TrackFactory.IsYandex(id))
            catalog.Remember(owner, tracks);

        var connected = connections.Find(owner) is not null;
        return connected && request.Provider is null && id is null
            ? SearchPageFactory.Group(tracks, request.Limit)
            : new SearchPage(tracks, connected);
    }

    internal async Task<Track> LookupAsync(PlaybackOwner owner, string id, CancellationToken cancellationToken) =>
        catalog.Find(owner, id) ?? await RunAsync(ct => ResolveAsync(owner, id, ct), cancellationToken);

    // Даже если в поле знакомства вставили ссылку, для него запрашиваем только метаданные поиска.
    internal Task<Track[]> SearchMetadataAsync(
        PlaybackOwner owner, string query, int limit, CancellationToken cancellationToken) =>
        RunAsync(ct => catalog.SearchAsync(owner, query, limit, null, null, ct), cancellationToken);

    private async Task<Track> ResolveAsync(PlaybackOwner owner, string id, CancellationToken cancellationToken)
    {
        if (!TrackFactory.IsYandex(id))
            return TrackFactory.Create(id, await resolver.ResolveAsync(id, cancellationToken));

        var track = await connections.Require(owner).RequestAsync(
            client => client.GetAsync(id[TrackFactory.YandexPrefix.Length..], cancellationToken));

        return TrackFactory.Create(track);
    }

    public Task<YouTubeAlbum> GetAlbumAsync(string id, CancellationToken cancellationToken) =>
        RunAsync(ct => search.GetAlbumAsync(id, ct), cancellationToken, album: true);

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
