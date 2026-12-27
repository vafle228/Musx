using System.Threading.RateLimiting;
using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Api.Models;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Api.Services.Interfaces;
using Musx.Core.Exceptions;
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
    private readonly IMusicCatalog catalog;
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
        TimeProvider clock,
        IMusicCatalog catalog)
    {
        this.limiter = limiter;
        this.preloadLimiter = preloadLimiter;
        this.resolver = resolver;
        this.connections = connections;
        this.audioClient = audioClient;
        this.store = store;
        this.tickets = tickets;
        this.wave = wave;
        this.catalog = catalog;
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
        var ticket = await PrepareSampleAsync(owner, baseUrl, trackId, cancellationToken);
        tickets.Save(ticket);

        return ticket;
    }

    // Служебное прослушивание тоже не планирует смену песни, но у него отдельная проверка билета.
    internal async Task<MediaTicket> PrepareSampleAsync(
        PlaybackOwner owner, string baseUrl, string trackId, CancellationToken cancellationToken)
    {
        var connection = TrackFactory.IsYandex(trackId) ? connections.Require(owner) : null;
        var prepared = await RunAsync(token => PrepareTrackAsync(trackId, connection, token), cancellationToken);

        return PreparationFactory.CreateTicket(owner, baseUrl, connection, prepared, clock.GetUtcNow());
    }

    private async Task<Reservation> PreparePlaybackAsync(
        PlaybackOwner owner, string baseUrl, PrepareRequest request, CancellationToken cancellationToken)
    {
        var session = await store.GetSessionAsync(owner, cancellationToken);
        var yandex = connections.Find(owner);
        Entry selected;
        PreloadedEntry? preload = null;
        PlaybackSession? next = null;
        if (request.Preload)
        {
            selected = await wave.SelectPreloadAsync(owner, session, request, cancellationToken);
            preload = new PreloadedEntry(selected.EntryId, selected.Track.TrackId, selected.SourceId, request.LikedTrackIds);
        }
        else
        {
            next = await wave.PlanAsync(owner, session, request, cancellationToken);
            selected = next.Queue.Current!;
        }

        var automatic = selected is { Origin: "wave", Explicit: false, Pinned: false }
            && request.Target.Type is "wave" or "entry";
        var manualReplacement = request.Target is { Type: "entry" or "previous", TrackId: not null };
        var observedAt = clock.GetUtcNow();
        (Track Track, PreparedAudio Audio) playback;
        try
        {
            playback = automatic || manualReplacement
                ? await PreparePublicationAsync(selected.Track, request, yandex, cancellationToken)
                : (selected.Track, await PrepareTrackAsync(selected.Track.TrackId, yandex, cancellationToken));
        }
        catch (Exception exception) when (request.Target is { Type: "wave", TrackId: null }
            && IsUnavailable(exception))
        {
            // Когда исчерпаны публикации первой рекомендации, оставляем прежний запасной старт с другой песни.
            cancellationToken.ThrowIfCancellationRequested();
            var queue = next!.Queue;
            var alternative = queue.Upcoming.FirstOrDefault(item => item.Origin == "wave");
            if (alternative is null)
                throw;

            var rest = queue.Upcoming.Where(item => item != alternative).ToArray();
            next = next.Omit(selected.Track) with { Queue = queue with { Current = alternative, Upcoming = rest } };
            selected = alternative;
            playback = await PreparePublicationAsync(selected.Track, request, yandex, cancellationToken);
        }

        var replacement = playback.Track.TrackId == selected.Track.TrackId ? null : playback.Track;
        if (automatic || manualReplacement)
        {
            // В плане остаётся исходная позиция для повторной проверки связи при активации.
            selected = selected with
            {
                Track = playback.Track, SourceId = playback.Track.DefaultSourceId,
                SelectionMode = manualReplacement ? "manual" : selected.SelectionMode
            };
        }

        var connection = TrackFactory.IsYandex(selected.Track.TrackId) ? yandex : null;
        var prepared = playback.Audio;
        var ticket = PreparationFactory.CreateTicket(owner, baseUrl, connection, prepared, clock.GetUtcNow());
        var reservation = PreparationFactory.Create(ticket, selected) with { ObservedAt = observedAt };
        catalog.ObservePlayback(reservation.Preparation.Track, observedAt);

        return reservation with { Next = next, Preload = preload, Replacement = replacement };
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

    private async Task<(Track Track, PreparedAudio Audio)> PreparePublicationAsync(
        Track original, PrepareRequest request, YandexSession? yandex, CancellationToken cancellationToken)
    {
        var requestedId = request.Target.TrackId;
        if (requestedId == original.TrackId)
            throw new ApiException(ApiErrors.InvalidRequest);
        if (requestedId is not null && TrackFactory.IsYandex(requestedId) && yandex is null)
            throw new ApiException(ApiErrors.YandexNotConnected);

        var snapshot = await catalog.SnapshotAsync(cancellationToken);
        var members = snapshot.Members(original.TrackId);
        var publications = members.Count > 1 ? await catalog.PublicationsAsync(members, cancellationToken) : [];
        var known = publications.FirstOrDefault(track => track.TrackId == original.TrackId);
        if (known is not null && MusicCatalog.Changed(known, original))
            snapshot = snapshot.WithSuspended([original.TrackId]);

        var options = publications.Append(original)
            .DistinctBy(track => track.TrackId)
            .Where(track => (requestedId is null || requestedId == track.TrackId)
                && !snapshot.Hidden(track.TrackId) && track.Sources[0].Available
                && (yandex is not null || !TrackFactory.IsYandex(track.TrackId))
                && snapshot.Same(original.TrackId, track.TrackId) == true)
            .OrderByDescending(track => track.Sources[0].Provider == request.PreferredProvider)
            .ThenByDescending(track => track.Sources[0] is { Official: true, Kind: "audio" })
            .ThenByDescending(track => track.TrackId == original.TrackId)
            .ToArray();
        for (var index = 0; index < options.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var option = options[index];
            try
            {
                var requestedAt = clock.GetUtcNow();
                var audio = await PrepareTrackAsync(option.TrackId, yandex, cancellationToken);
                if (audio.Audio.Availability is "private" or "unlisted")
                    continue;

                if (option.TrackId != original.TrackId)
                {
                    var resolved = TrackFactory.Create(option.TrackId, audio.Audio);
                    if (MusicCatalog.Changed(option, resolved))
                    {
                        // Фоновая запись могла ещё не приостановить связь. Не подменяем трек другой версией.
                        catalog.ObservePlayback(resolved, requestedAt);
                        continue;
                    }
                }

                return (option, audio);
            }
            catch (Exception exception) when (index + 1 < options.Length && IsUnavailable(exception))
            {
                // Пробуем следующую подтверждённую публикацию в пределах общего срока подготовки.
            }
        }

        if (requestedId is not null)
            throw new PlaybackException(PlaybackErrorCode.QueueChanged);

        throw new ApiException(ApiErrors.TrackUnavailable);
    }

    private static bool IsUnavailable(Exception exception) =>
        exception is MediaException or YandexMusicException or YouTubeException
            { Code: YouTubeErrorCode.AudioUnavailable or YouTubeErrorCode.InvalidAudioStream or YouTubeErrorCode.ProviderUnavailable }
        || exception is ApiException failure && failure.Error == ApiErrors.TrackUnavailable;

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
