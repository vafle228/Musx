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

    private const string DownloadTarget = "download";
    private const string ManualOrigin = "manual";
    private static readonly TimeSpan PreparationTimeout = TimeSpan.FromSeconds(45);

    private readonly ConcurrencyLimiter limiter;
    private readonly ConcurrencyLimiter preloadLimiter;
    private readonly IYouTubeResolver resolver;
    private readonly YandexConnections connections;
    private readonly AudioStreamClient audioClient;
    private readonly PlaybackStore store;
    private readonly PlaybackTickets tickets;
    private readonly WaveService wave;
    private readonly TimeProvider clock;

    public PreparationService(
        ConcurrencyLimiter limiter,
        [FromKeyedServices(PreloadLimiterKey)] ConcurrencyLimiter preloadLimiter,
        IYouTubeResolver resolver,
        YandexConnections connections,
        AudioStreamClient audioClient,
        PlaybackStore store,
        PlaybackTickets tickets,
        WaveService wave,
        TimeProvider clock)
    {
        this.limiter = limiter;
        this.preloadLimiter = preloadLimiter;
        this.resolver = resolver;
        this.connections = connections;
        this.audioClient = audioClient;
        this.store = store;
        this.tickets = tickets;
        this.wave = wave;
        this.clock = clock;
    }

    public async Task<Preparation> PrepareAsync(
        PlaybackOwner owner,
        string baseUrl,
        PrepareRequest request,
        CancellationToken cancellationToken)
    {
        var download = request.Target?.Type == DownloadTarget;
        var item = await RunAsync(token => download
            ? PrepareDownloadAsync(owner, baseUrl, request, token)
            : PreparePlaybackAsync(owner, baseUrl, request, token), cancellationToken, request.Preload || download);
        tickets.Save(item);

        return item.Preparation;
    }

    private async Task<Reservation> PrepareDownloadAsync(
        PlaybackOwner owner, string baseUrl, PrepareRequest request, CancellationToken cancellationToken)
    {
        if (request.Target is not { TrackId: { } id, MoodId: null, EntryId: null, ListId: null }
            || request.Preload || request.AdvanceCount is not null || request.SkippedEntryId is not null
            || request.LikedTrackIds is not null)
            throw new ApiException(ApiErrors.InvalidRequest);

        EntryFactory.ValidateTrack(id, request.SourceId);

        var connection = TrackFactory.IsYandex(id) ? connections.Require(owner) : null;
        var track = await wave.TrackForPreparationAsync(owner, id, cancellationToken);
        var prepared = await PrepareTrackAsync(id, connection, cancellationToken);
        var ticket = PreparationFactory.CreateTicket(owner, baseUrl, connection, prepared, clock.GetUtcNow());
        var item = PreparationFactory.Create(ticket, EntryFactory.Create(track, ManualOrigin, request.SourceId), download: true);

        if (!owner.Guest)
            await store.RememberDownloadAsync(owner.Id, item.Preparation.Track, cancellationToken);

        return item;
    }

    internal async Task<MediaTicket> PreparePreviewAsync(
        PlaybackOwner owner, string baseUrl, string trackId, CancellationToken cancellationToken)
    {
        var connection = TrackFactory.IsYandex(trackId) ? connections.Require(owner) : null;
        var prepared = await RunAsync(token => PrepareTrackAsync(trackId, connection, token), cancellationToken);
        var ticket = PreparationFactory.CreateTicket(owner, baseUrl, connection, prepared, clock.GetUtcNow());
        tickets.Save(ticket);

        return ticket;
    }

    private async Task<Reservation> PreparePlaybackAsync(
        PlaybackOwner owner, string baseUrl, PrepareRequest request, CancellationToken cancellationToken)
    {
        var session = await store.GetSessionAsync(owner, cancellationToken);
        var yandex = connections.Find(owner);
        Entry selected;
        PreparedAudio prepared;
        PreloadedEntry? preload = null;
        PlaybackSession? next = null;
        if (request.Preload)
        {
            selected = await wave.SelectPreloadAsync(owner, session, request, cancellationToken);
            prepared = await PrepareTrackAsync(selected.Track.TrackId, yandex, cancellationToken);
            preload = new PreloadedEntry(selected.EntryId, request.LikedTrackIds);
        }
        else
        {
            var plan = await wave.PlanAsync(owner, session, request, cancellationToken);
            (next, prepared) = await PrepareSelectionAsync(plan, request.Target, yandex, cancellationToken);
            selected = next.Queue.Current!;
        }

        var connection = TrackFactory.IsYandex(selected.Track.TrackId) ? yandex : null;
        var ticket = PreparationFactory.CreateTicket(owner, baseUrl, connection, prepared, clock.GetUtcNow());

        return PreparationFactory.Create(ticket, selected) with { Next = next, Preload = preload };
    }

    private async Task<T> RunAsync<T>(
        Func<CancellationToken, Task<T>> prepare, CancellationToken cancellationToken, bool preload = false)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Фон занимает не больше трёх общих мест. Последнее оставляем для явного выбора слушателя.
        using var background = preload ? preloadLimiter.AttemptAcquire() : null;
        if (background is { IsAcquired: false })
            throw new ApiException(ApiErrors.Busy);

        using var lease = limiter.AttemptAcquire();
        if (!lease.IsAcquired)
            throw new ApiException(ApiErrors.Busy);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(PreparationTimeout);
        try
        {
            var result = await prepare(timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();

            return result;
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ApiException(ApiErrors.Timeout, exception);
        }
    }

    public async Task<PlaybackQueue> ActivateAsync(
        PlaybackOwner owner, long revision, Activation request, CancellationToken cancellationToken)
    {
        var session = await store.GetSessionAsync(owner, cancellationToken, revision);
        var item = tickets.GetPending(owner, request.PreparationId);
        var next = item.Next;
        if (item.Preload is { } preload)
        {
            var target = new Target("entry", EntryId: preload.EntryId);
            var selection = new PrepareRequest(target, LikedTrackIds: preload.LikedTrackIds,
                SkippedEntryId: request.SkippedEntryId, AdvanceCount: request.AdvanceCount);
            next = await wave.PlanAsync(owner, session, selection, cancellationToken, preloaded: true);
        }
        else if (next is null || request.SkippedEntryId is not null || request.AdvanceCount is not null)
            throw new ApiException(ApiErrors.InvalidRequest);

        // Чтение профиля было вне блокировки. Повторно проверим версию и билет при записи.
        return await store.ActivateAsync(owner, request.PreparationId, revision, next, cancellationToken);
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
