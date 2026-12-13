using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Api.Models;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Core.Exceptions;
using Musx.Core.Playback;
using Musx.Infrastructure.Persistence;
using WaveFeedback = Musx.Core.Entities.WaveFeedback;

namespace Musx.Api.Services;

public sealed class QueueService
{
    private readonly PlaybackStore store;
    private readonly SearchService search;
    private readonly AppDbContext database;
    private readonly IMemoryCache cache;

    public QueueService(
        PlaybackStore store, SearchService search, AppDbContext database, IMemoryCache cache)
    {
        this.store = store;
        this.search = search;
        this.database = database;
        this.cache = cache;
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

        return await store.UpdateAsync(owner, revision, session =>
        {
            var queue = session.Queue;
            var rest = queue.Upcoming.Where(entry => entry.Origin != "wave"
                || !added.SameRecording(TrackFactory.Candidate(entry.Track)));
            Entry[] upcoming = request.Placement == "next" ? [item, .. rest] : [.. rest, item];

            return Task.FromResult(session with { Queue = queue with { Upcoming = upcoming } });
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

                upcoming.Insert(index, item);
            }
            else if (item.Origin == "wave")
                session = session.Omit(item.Track);

            var queue = session.Queue with { Upcoming = upcoming.ToArray() };

            return Task.FromResult(session with { Queue = queue });
        }, cancellationToken);

    public async Task<Feedback> ReduceSimilarAsync(
        PlaybackOwner owner, long revision, FeedbackRequest request, CancellationToken cancellationToken)
    {
        if (request.Action != "less_like_this" || string.IsNullOrWhiteSpace(request.EntryId))
            throw new ApiException(ApiErrors.InvalidRequest);

        var id = Guid.NewGuid();
        Replacement? replacement = null;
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

            var upcoming = session.Queue.Upcoming;
            var index = Array.FindIndex(upcoming, item => item.Origin == "wave");
            if (index < 0)
                return session;

            var candidate = ReplacementTrack(session, current.Track);
            if (candidate is null)
                return session;

            replacement = new Replacement(upcoming[index], EntryFactory.Create(candidate, "wave"));
            var change = new FeedbackChange(current.EntryId, index, replacement);
            cache.Set((owner, id), change, TimeSpan.FromDays(1));

            return Replace(session.Omit(replacement.Removed.Track), index, replacement.Inserted);
        }, cancellationToken);

        return new Feedback(id, queue, replacement);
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

            var change = cache.Get<FeedbackChange>((owner, id));
            cache.Remove((owner, id));
            if (change is null || session.Queue.Current?.EntryId != change.CurrentId
                || session.Queue.Upcoming.ElementAtOrDefault(change.Index)?.EntryId != change.Replacement.Inserted.EntryId)
                return session;

            var removed = change.Replacement.Removed;
            var original = TrackFactory.Candidate(removed.Track);
            if (session.Queue.Upcoming.Any(entry => entry.Origin == "manual"
                && original.SameRecording(TrackFactory.Candidate(entry.Track))))
                return session;

            var omitted = session.Omitted.Where(track => track.TrackId != removed.Track.TrackId).ToArray();

            return Replace(session with { Omitted = omitted }, change.Index, removed);
        }, cancellationToken);

    private static Track? ReplacementTrack(PlaybackSession session, Track current)
    {
        var used = session.Queue.Upcoming.Select(item => item.Track)
            .Concat(session.Recent).Concat(session.Omitted).Select(TrackFactory.Candidate).ToArray();

        var artist = WaveCandidate.NormalizeArtist(current.Artist);
        return session.Alternatives.FirstOrDefault(track => !used.Any(TrackFactory.Candidate(track).SameRecording)
            && !string.Equals(WaveCandidate.NormalizeArtist(track.Artist), artist, StringComparison.OrdinalIgnoreCase));
    }

    private static PlaybackSession Replace(PlaybackSession session, int index, Entry item)
    {
        var upcoming = session.Queue.Upcoming.ToArray();
        upcoming[index] = item;

        return session with { Queue = session.Queue with { Upcoming = upcoming } };
    }
}
