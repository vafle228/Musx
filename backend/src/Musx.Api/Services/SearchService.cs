using System.Threading.RateLimiting;
using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Api.Mappers;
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

    public SearchService(
        [FromKeyedServices(LimiterKey)] ConcurrencyLimiter limiter,
        IYouTubeSearch search,
        IYouTubeResolver resolver,
        WaveCatalog catalog)
    {
        this.limiter = limiter;
        this.search = search;
        this.resolver = resolver;
        this.catalog = catalog;
    }

    public async Task<SearchPage> SearchAsync(SearchRequest request, CancellationToken cancellationToken)
    {
        var query = request.Query.Trim();
        if (query.Contains('\0'))
            throw new ApiException(ApiErrors.InvalidRequest);

        var videoId = YouTubeLink.GetVideoId(query);
        cancellationToken.ThrowIfCancellationRequested();
        using var lease = limiter.AttemptAcquire();
        if (!lease.IsAcquired)
            throw new ApiException(ApiErrors.RateLimited);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SearchTimeout);

        try
        {
            if (videoId is not null)
            {
                var audio = await resolver.ResolveAsync(videoId, timeout.Token);

                return new SearchPage([TrackFactory.Create(videoId, audio)]);
            }

            var results = await search.SearchAsync(query, request.Limit, timeout.Token);

            var tracks = results.Select(TrackFactory.Create).ToArray();
            catalog.Remember(tracks);

            return new SearchPage(tracks);
        }
        catch (YouTubeException exception) when (videoId is not null &&
            exception.Code is YouTubeErrorCode.AudioUnavailable or YouTubeErrorCode.InvalidAudioStream)
        {
            throw new ApiException(ApiErrors.TrackUnavailable, exception);
        }
        catch (YouTubeException exception)
        {
            throw new ApiException(ApiErrors.ProviderUnavailable, exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ApiException(ApiErrors.ProviderUnavailable, exception);
        }
    }

    public async Task<YouTubeAlbum> GetAlbumAsync(string id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var lease = limiter.AttemptAcquire();
        if (!lease.IsAcquired)
            throw new ApiException(ApiErrors.RateLimited);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SearchTimeout);
        try
        {
            return await search.GetAlbumAsync(id, timeout.Token);
        }
        catch (YouTubeException exception)
        {
            var error = exception.Code switch
            {
                YouTubeErrorCode.AlbumTooLong => ApiErrors.AlbumTooLong,
                YouTubeErrorCode.AudioUnavailable => ApiErrors.AlbumUnavailable,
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
