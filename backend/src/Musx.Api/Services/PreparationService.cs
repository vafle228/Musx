using System.Threading.RateLimiting;
using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Api.Models;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Infrastructure.Providers.YouTube;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using Musx.Infrastructure.Providers.YouTube.Interfaces;

namespace Musx.Api.Services;

public sealed class PreparationService
{
    private static readonly TimeSpan PreparationTimeout = TimeSpan.FromSeconds(45);

    private readonly ConcurrencyLimiter limiter;
    private readonly IYouTubeResolver resolver;
    private readonly YouTubeAudioClient audioClient;
    private readonly PlaybackStore store;
    private readonly TimeProvider clock;

    public PreparationService(
        ConcurrencyLimiter limiter,
        IYouTubeResolver resolver,
        YouTubeAudioClient audioClient,
        PlaybackStore store,
        TimeProvider clock)
    {
        this.limiter = limiter;
        this.resolver = resolver;
        this.audioClient = audioClient;
        this.store = store;
        this.clock = clock;
    }

    public async Task<Preparation> PrepareAsync(
        PlaybackOwner owner,
        string baseUrl,
        PrepareRequest request,
        CancellationToken cancellationToken)
    {
        if (request.Target is not { Type: "track", TrackId: var id } || !YouTubeResolver.IsValidId(id))
            throw new ApiException(ApiErrors.InvalidTrack);

        if (request.SourceId is not null && request.SourceId != TrackFactory.YouTubeSourceId(id))
            throw new ApiException(ApiErrors.InvalidSource);

        cancellationToken.ThrowIfCancellationRequested();
        using var lease = limiter.AttemptAcquire();
        if (!lease.IsAcquired)
            throw new ApiException(ApiErrors.Busy);

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(PreparationTimeout);

            var source = await resolver.ResolveAsync(id, timeout.Token);
            var audio = await audioClient.PrepareAsync(source, timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();

            var now = clock.GetUtcNow();
            if (source.ExpiresAt <= now)
                throw new YouTubeException(YouTubeErrorCode.InvalidLink);

            var item = PreparationFactory.Create(owner, baseUrl, id, request.SourceId is not null, audio, now);
            store.Save(item);

            return item.Preparation;
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ApiException(ApiErrors.Timeout, exception);
        }
    }
}
