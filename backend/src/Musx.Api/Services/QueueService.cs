using Microsoft.EntityFrameworkCore;
using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Api.Models;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Api.Services.Interfaces;
using Musx.Core.Exceptions;
using Musx.Infrastructure.Persistence;
using WaveFeedback = Musx.Core.Entities.WaveFeedback;

namespace Musx.Api.Services;

public sealed class QueueService
{
    private readonly PlaybackStore store;
    private readonly SearchService search;
    private readonly AppDbContext database;
    private readonly IMusicCatalog musicCatalog;

    public QueueService(PlaybackStore store, SearchService search, AppDbContext database, IMusicCatalog musicCatalog)
    {
        this.store = store;
        this.search = search;
        this.database = database;
        this.musicCatalog = musicCatalog;
    }

    public async Task<PlaybackQueue> EnqueueAsync(
        PlaybackOwner owner, long revision, EnqueueRequest request, CancellationToken cancellationToken)
    {
        if (request.Placement is not ("next" or "last") || revision < 0)
            throw new ApiException(ApiErrors.InvalidRequest);

        EntryFactory.ValidateTrack(request.TrackId, request.SourceId);
        var track = await search.LookupAsync(owner, request.TrackId, cancellationToken);
        var item = EntryFactory.Create(track, "manual", request.SourceId);
        var added = TrackFactory.Candidate(track);
        var snapshot = await musicCatalog.SnapshotAsync(cancellationToken);

        return await store.UpdateAsync(owner, revision, session =>
        {
            var queue = session.Queue;
            var rest = queue.Upcoming.Where(entry => entry.Origin != "wave" || entry.Pinned
                || !added.SameRecording(TrackFactory.Candidate(entry.Track), snapshot));
            Entry[] upcoming = request.Placement == "next" ? [item, .. rest] : [.. rest, item];

            return Task.FromResult(session with { Queue = queue with { Upcoming = upcoming, WaveExhausted = false } });
        }, cancellationToken);
    }

    public Task<PlaybackQueue> EditAsync(
        PlaybackOwner owner, long revision, string entryId, MoveRequest? move, CancellationToken cancellationToken) =>
        store.UpdateAsync(owner, revision, session =>
        {
            var upcoming = session.Queue.Upcoming.ToList();
            var item = upcoming.FirstOrDefault(entry => entry.EntryId == entryId)
                ?? throw new ApiException(ApiErrors.MissingEntry);
            upcoming.Remove(item);

            if (move is not null)
            {
                var index = move.BeforeEntryId is null
                    ? upcoming.Count
                    : upcoming.FindIndex(entry => entry.EntryId == move.BeforeEntryId);
                if (index < 0)
                    throw new ApiException(ApiErrors.MissingEntry);

                upcoming.Insert(index, item.Origin == "wave" ? item with { Pinned = true } : item);
            }
            else if (session.Queue.WaveActive)
                session = session.Omit(item.Track);

            var queue = session.Queue with { Upcoming = upcoming.ToArray() };

            return Task.FromResult(session with { Queue = queue });
        }, cancellationToken);

    public Task<PlaybackQueue> ShuffleAsync(PlaybackOwner owner, long revision, CancellationToken cancellationToken) =>
        store.UpdateAsync(owner, revision, session =>
        {
            var original = session.Queue.Upcoming;
            var shuffled = original.ToArray();
            if (shuffled.Length > 1)
            {
                do
                {
                    Random.Shared.Shuffle(shuffled);
                } while (shuffled.SequenceEqual(original));
            }

            var queue = session.Queue with { Upcoming = shuffled };

            return Task.FromResult(session with { Queue = queue });
        }, cancellationToken);

    public async Task<Feedback> ReduceSimilarAsync(
        PlaybackOwner owner, long revision, FeedbackRequest request, CancellationToken cancellationToken)
    {
        if (request.Action != "less_like_this" || string.IsNullOrWhiteSpace(request.EntryId))
            throw new ApiException(ApiErrors.InvalidRequest);

        var id = Guid.NewGuid();
        var queue = await store.UpdateAsync(owner, revision, async session =>
        {
            var current = session.Queue.Current;
            if (current is null || current.EntryId != request.EntryId)
                throw new PlaybackException(PlaybackErrorCode.QueueChanged);

            var feedback = new WaveFeedback
            {
                FeedbackId = id,
                UserId = owner.Id,
                TrackId = current.Track.TrackId,
                Artist = current.Track.Artist
            };
            if (owner.Guest)
                session = session with { GuestFeedback = [.. session.GuestFeedback, feedback] };
            else
            {
                database.WaveFeedback.Add(feedback);
                await database.SaveChangesAsync(cancellationToken);
            }

            return session;
        }, cancellationToken);

        return new Feedback(id, queue);
    }

    public Task<PlaybackQueue> UndoAsync(
        PlaybackOwner owner, long revision, Guid id, CancellationToken cancellationToken) =>
        store.UpdateAsync(owner, revision, async session =>
        {
            if (owner.Guest)
            {
                var remaining = session.GuestFeedback.Where(row => row.FeedbackId != id).ToArray();
                if (remaining.Length == session.GuestFeedback.Length)
                    throw new ApiException(ApiErrors.MissingEntry);

                session = session with { GuestFeedback = remaining };
            }
            else
            {
                var deleted = await database.WaveFeedback
                    .Where(row => row.UserId == owner.Id && row.FeedbackId == id).ExecuteDeleteAsync(cancellationToken);
                if (deleted == 0)
                    throw new ApiException(ApiErrors.MissingEntry);
            }

            return session;
        }, cancellationToken);
}
