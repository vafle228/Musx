using System.Threading.RateLimiting;
using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Api.Models;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Infrastructure.Providers.YouTube;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using Musx.Infrastructure.Providers.YouTube.Interfaces;
using Musx.Infrastructure.Providers.YouTube.Models;

namespace Musx.Api.Services;

public sealed class PreparationService
{
    private static readonly TimeSpan PreparationTimeout = TimeSpan.FromSeconds(45);

    private readonly ConcurrencyLimiter limiter;
    private readonly IYouTubeResolver resolver;
    private readonly YouTubeAudioClient audioClient;
    private readonly PlaybackStore store;
    private readonly WaveService wave;
    private readonly TimeProvider clock;

    public PreparationService(
        ConcurrencyLimiter limiter,
        IYouTubeResolver resolver,
        YouTubeAudioClient audioClient,
        PlaybackStore store,
        WaveService wave,
        TimeProvider clock)
    {
        this.limiter = limiter;
        this.resolver = resolver;
        this.audioClient = audioClient;
        this.store = store;
        this.wave = wave;
        this.clock = clock;
    }

    public async Task<Preparation> PrepareAsync(
        PlaybackOwner owner,
        string baseUrl,
        PrepareRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var lease = limiter.AttemptAcquire();
        if (!lease.IsAcquired)
            throw new ApiException(ApiErrors.Busy);

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(PreparationTimeout);

            var session = store.GetSession(owner);
            var next = await wave.PlanAsync(owner, session, request, timeout.Token);
            var (plan, prepared) = await PrepareSelectionAsync(next, request.Target, timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();

            var now = clock.GetUtcNow();
            if (prepared.Audio.ExpiresAt <= now)
                throw new YouTubeException(YouTubeErrorCode.InvalidLink);

            var item = PreparationFactory.Create(owner, baseUrl, plan, prepared, now);
            store.Save(item);

            return item.Preparation;
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ApiException(ApiErrors.Timeout, exception);
        }
    }

    private async Task<(PlaybackSession Plan, PreparedAudio Prepared)> PrepareSelectionAsync(
        PlaybackSession session, Target target, CancellationToken cancellationToken)
    {
        var queue = session.Queue;
        var id = queue.Current!.Track.TrackId;
        try
        {
            return (session, await PrepareTrackAsync(id, cancellationToken));
        }
        catch (Exception exception) when (target is { Type: "wave", TrackId: null }
            && exception is MediaException or YouTubeException
                { Code: YouTubeErrorCode.AudioUnavailable or YouTubeErrorCode.InvalidAudioStream })
        {
            // Один запасной вариант для автоматического старта. Явный выбор слушателя не подменяем.
            cancellationToken.ThrowIfCancellationRequested();
            var alternative = queue.Upcoming.FirstOrDefault(item => item.Origin == "wave");
            if (alternative is null)
                throw;

            var rest = queue.Upcoming.Where(item => item != alternative).ToArray();
            var plan = session.Omit(id) with { Queue = queue with { Current = alternative, Upcoming = rest } };

            return (plan, await PrepareTrackAsync(alternative.Track.TrackId, cancellationToken));
        }
    }

    private async Task<PreparedAudio> PrepareTrackAsync(string trackId, CancellationToken cancellationToken)
    {
        var source = await resolver.ResolveAsync(trackId, cancellationToken);

        return await audioClient.PrepareAsync(source, cancellationToken);
    }
}
