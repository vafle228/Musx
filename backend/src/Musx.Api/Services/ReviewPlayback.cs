using Microsoft.Extensions.Caching.Memory;
using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Api.Filters;
using Musx.Api.Models;
using Musx.Api.Models.Responses;
using Musx.Infrastructure.Persistence.Recognition;

namespace Musx.Api.Services;

public sealed class ReviewPlayback
{
    internal static readonly TimeSpan AccessInterval = TimeSpan.FromMilliseconds(500);

    private readonly AdministratorStore administrators;
    private readonly PreparationService preparations;
    private readonly IMemoryCache cache;
    private readonly TimeProvider clock;
    private readonly YandexConnections connections;

    public ReviewPlayback(
        AdministratorStore administrators,
        PreparationService preparations,
        IMemoryCache cache,
        TimeProvider clock,
        YandexConnections connections)
    {
        this.administrators = administrators;
        this.preparations = preparations;
        this.cache = cache;
        this.clock = clock;
        this.connections = connections;
    }

    internal async Task<Media> PrepareAsync(
        AccountSession session, Guid grantId, string baseUrl, string trackId, CancellationToken cancellationToken)
    {
        if (!TrackFactory.IsValidId(trackId))
            throw new ApiException(ApiErrors.InvalidTrack);

        var revision = await administrators.RevisionAsync(trackId, cancellationToken)
            ?? throw new ApiException(ApiErrors.TrackUnavailable);

        var owner = new PlaybackOwner(session.Id);
        var media = await preparations.PrepareSampleAsync(owner, baseUrl, trackId, cancellationToken);
        if (media.Prepared.Audio.Availability is not (null or "public"))
            throw new ApiException(ApiErrors.TrackUnavailable);

        var review = new ReviewTicket(media, grantId, session.TokenHash, trackId, revision);
        if (!await ValidAsync(review, cancellationToken))
            throw new ApiException(ApiErrors.AdministratorRequired);

        // Не публикуем билет в PlaybackTickets. Обычный /media и активация очереди его не примут.
        cache.Set((typeof(ReviewTicket), media.Id), review, media.State.MediaExpiresAt);

        return new Media($"{baseUrl}/media/review/{media.Id}?ticket={media.Ticket}",
            media.State.MediaExpiresAt, media.Prepared.SizeBytes, media.Prepared.Audio.ContentType);
    }

    internal async Task<ReviewTicket> OpenAsync(string id, string? ticket, CancellationToken cancellationToken)
    {
        var review = cache.Get<ReviewTicket>((typeof(ReviewTicket), id));
        if (review is null || review.Media.Ticket != ticket || !await ValidAsync(review, cancellationToken))
            throw new ApiException(ApiErrors.InvalidTicket);

        return review;
    }

    private async Task<bool> ValidAsync(ReviewTicket review, CancellationToken cancellationToken)
    {
        var media = review.Media;

        return media.State.MediaExpiresAt > clock.GetUtcNow()
            && (media.ConnectionId is null || connections.Find(media.Owner)?.Id == media.ConnectionId)
            && await administrators.RevisionAsync(review.TrackId, cancellationToken) == review.Revision
            && await administrators.IsCurrentAsync(media.Owner.Id, review.GrantId, review.SessionHash, cancellationToken);
    }

    internal async Task MonitorAsync(
        ReviewTicket review, CancellationTokenSource revoked, CancellationToken finished)
    {
        try
        {
            while (true)
            {
                await Task.Delay(AccessInterval, clock, finished);
                using var check = CancellationTokenSource.CreateLinkedTokenSource(finished);
                check.CancelAfter(TimeSpan.FromSeconds(2));
                if (!await ValidAsync(review, check.Token))
                    return;
            }
        }
        catch (OperationCanceledException) when (finished.IsCancellationRequested)
        {
            // Клиент закрывает поток и при обычной перемотке.
        }
        finally
        {
            // При ошибке проверки прекращаем уже открытый поток.
            if (!finished.IsCancellationRequested)
                await revoked.CancelAsync();
        }
    }
}
