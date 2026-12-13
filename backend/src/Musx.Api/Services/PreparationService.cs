using System.Threading.RateLimiting;
using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Api.Models;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Infrastructure.Providers;
using Musx.Infrastructure.Providers.Exceptions;
using Musx.Infrastructure.Providers.Models;
using Musx.Infrastructure.Providers.Yandex.Exceptions;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using Musx.Infrastructure.Providers.YouTube.Interfaces;

namespace Musx.Api.Services;

public sealed class PreparationService
{
    public const string PreloadLimiterKey = "preload";

    private static readonly TimeSpan PreparationTimeout = TimeSpan.FromSeconds(45);

    private readonly ConcurrencyLimiter limiter;
    private readonly ConcurrencyLimiter preloadLimiter;
    private readonly IYouTubeResolver resolver;
    private readonly YandexConnections connections;
    private readonly AudioStreamClient audioClient;
    private readonly PlaybackStore store;
    private readonly WaveService wave;
    private readonly TimeProvider clock;

    public PreparationService(
        ConcurrencyLimiter limiter,
        [FromKeyedServices(PreloadLimiterKey)] ConcurrencyLimiter preloadLimiter,
        IYouTubeResolver resolver,
        YandexConnections connections,
        AudioStreamClient audioClient,
        PlaybackStore store,
        WaveService wave,
        TimeProvider clock)
    {
        this.limiter = limiter;
        this.preloadLimiter = preloadLimiter;
        this.resolver = resolver;
        this.connections = connections;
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

        // Фон занимает не больше трёх общих мест. Последнее оставляем для явного выбора слушателя.
        using var background = request.Preload ? preloadLimiter.AttemptAcquire() : null;
        if (background is { IsAcquired: false })
            throw new ApiException(ApiErrors.Busy);

        using var lease = limiter.AttemptAcquire();
        if (!lease.IsAcquired)
            throw new ApiException(ApiErrors.Busy);

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(PreparationTimeout);

            var session = store.GetSession(owner);
            var yandex = connections.Find(owner);
            Entry selected;
            PreparedAudio prepared;
            PreloadedEntry? preload = null;
            PlaybackSession? next = null;
            if (request.Preload)
            {
                selected = wave.SelectPreload(owner, session, request);
                prepared = await PrepareTrackAsync(selected.Track.TrackId, yandex, timeout.Token);
                preload = new PreloadedEntry(selected.EntryId, request.LikedTrackIds);
            }
            else
            {
                var plan = await wave.PlanAsync(owner, session, request, timeout.Token);
                (next, prepared) = await PrepareSelectionAsync(plan, request.Target, yandex, timeout.Token);
                selected = next.Queue.Current!;
            }

            timeout.Token.ThrowIfCancellationRequested();

            var now = clock.GetUtcNow();
            if (prepared.Audio.ExpiresAt <= now)
                throw new YouTubeException(YouTubeErrorCode.InvalidLink);

            var connection = TrackFactory.IsYandex(selected.Track.TrackId) ? yandex : null;
            var item = PreparationFactory.Create(owner, baseUrl, selected, prepared, now) with
            {
                Next = next,
                Preload = preload,
                ConnectionId = connection?.Id,
                Disconnected = connection?.Disconnected ?? default
            };
            store.Save(item);

            return item.Preparation;
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ApiException(ApiErrors.Timeout, exception);
        }
    }

    public async Task<PlaybackQueue> ActivateAsync(
        PlaybackOwner owner, long revision, Activation request, CancellationToken cancellationToken)
    {
        var session = store.GetSession(owner, revision);
        var item = store.GetPending(owner, request.PreparationId);
        var next = item.Next;
        if (item.Preload is { } preload)
        {
            var target = new Target("entry", EntryId: preload.EntryId);
            var selection = new PrepareRequest(target, LikedTrackIds: preload.LikedTrackIds,
                SkippedEntryId: request.SkippedEntryId, AdvanceCount: request.AdvanceCount);
            next = await wave.PlanAsync(owner, session, selection, cancellationToken, preloaded: true);
        }
        else if (request.SkippedEntryId is not null || request.AdvanceCount is not null)
            throw new ApiException(ApiErrors.InvalidRequest);

        // Чтение профиля было вне блокировки. Повторно проверим версию и билет при записи.
        return await store.ActivateAsync(owner, request.PreparationId, revision, next!, cancellationToken);
    }

    private async Task<(PlaybackSession Plan, PreparedAudio Prepared)> PrepareSelectionAsync(
        PlaybackSession session, Target target, YandexSession? yandex, CancellationToken cancellationToken)
    {
        var queue = session.Queue;
        var id = queue.Current!.Track.TrackId;
        try
        {
            return (session, await PrepareTrackAsync(id, yandex, cancellationToken));
        }
        catch (Exception exception) when (target is { Type: "wave", TrackId: null }
            && exception is MediaException or YandexMusicException or YouTubeException
                { Code: YouTubeErrorCode.AudioUnavailable or YouTubeErrorCode.InvalidAudioStream })
        {
            // Один запасной вариант для автоматического старта. Явный выбор слушателя не подменяем.
            cancellationToken.ThrowIfCancellationRequested();
            var alternative = queue.Upcoming.FirstOrDefault(item => item.Origin == "wave");
            if (alternative is null)
                throw;

            var rest = queue.Upcoming.Where(item => item != alternative).ToArray();
            var plan = session.Omit(queue.Current.Track) with { Queue = queue with { Current = alternative, Upcoming = rest } };

            return (plan, await PrepareTrackAsync(alternative.Track.TrackId, yandex, cancellationToken));
        }
    }

    private async Task<PreparedAudio> PrepareTrackAsync(
        string trackId, YandexSession? yandex, CancellationToken cancellationToken)
    {
        var source = TrackFactory.IsYandex(trackId)
            ? await (yandex ?? throw new ApiException(ApiErrors.YandexNotConnected)).RequestAsync(
                client => client.ResolveAsync(trackId[TrackFactory.YandexPrefix.Length..], cancellationToken))
            : await resolver.ResolveAsync(trackId, cancellationToken);

        return await audioClient.PrepareAsync(source, cancellationToken);
    }
}
