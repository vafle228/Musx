using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Core.Playback;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using Musx.Infrastructure.Providers.YouTube.Models;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class WaveQueueTests : PlaybackFixture
{
    private const string MixId = "guestwave01";
    private const string SeedId = "guestwave02";

    [SetUp]
    public void SetRecommendations()
    {
        Search.Results =
        [
            new("guestwave00", "Интервью", "Ведущий", TimeSpan.FromMinutes(90), TrackKinds.Uncertain),
            new(MixId, "Сет", "DJ", TimeSpan.FromMinutes(70), TrackKinds.Mix),
            .. Enumerable.Range(2, 15).Select(i => new YouTubeSearchResult(
                $"guestwave{i:00}", $"Песня {i}", $"Артист {i}", TimeSpan.FromMinutes(3), TrackKinds.Music))
        ];
    }

    [Test]
    public async Task StartWave_PreservesManualOrderAndExcludesQueuedTracks_ForNewGuest()
    {
        // Arrange
        var first = await EnqueueAsync(0, VideoId);
        var queued = await EnqueueAsync(first.Revision, "jPQ2TD7DK1w");

        // Act
        var wave = await PlayAsync(new Target("wave"), queued.Revision);

        // Assert
        wave.WaveActive.Should().BeTrue();
        wave.Current!.Origin.Should().Be("wave");
        wave.Current.Track.TrackId.Should().BeOneOf("OWDcn7hl16A", "e1xCOsgWG0M", "q89Eze8hYSE", "uhC9fC6YXfk");
        wave.Upcoming.Take(2).Select(e => e.EntryId).Should().Equal(queued.Upcoming.Select(e => e.EntryId));
        var recommendations = wave.Upcoming.Skip(2).ToArray();
        recommendations.Should().HaveCount(5).And.OnlyContain(e => e.Origin == "wave");
        recommendations.Select(e => e.Track.Kind).Should().OnlyContain(k => k == TrackKinds.Music || k == TrackKinds.Mix);
        wave.Upcoming.Select(e => e.Track.TrackId).Append(wave.Current.Track.TrackId).Should().OnlyHaveUniqueItems();
    }

    [Test]
    public async Task StartWave_UsesChosenSourceAndOmitsSeedFromRecommendations_WhenSeededByTrack()
    {
        // Arrange
        var target = new Target("wave", TrackId: SeedId);
        var sourceId = "yt_" + SeedId;

        // Act
        var wave = await PlayAsync(target, 0, sourceId);

        // Assert
        wave.Current!.Track.TrackId.Should().Be(SeedId);
        wave.Current.SourceId.Should().Be(sourceId);
        wave.Current.SelectionMode.Should().Be("manual");
        wave.Upcoming.Should().NotBeEmpty().And.NotContain(e => e.Track.TrackId == SeedId);
        wave.Upcoming.Should().Contain(e => e.Track.TrackId.StartsWith("guestwave", StringComparison.Ordinal));
        wave.Upcoming.Should().NotContain(e => e.Track.TrackId == "guestwave00");
    }

    [Test]
    public async Task StartWave_RejectsAmbiguousSeed_WhenTrackAndMoodAreBothProvided()
    {
        // Arrange
        var target = new Target("wave", TrackId: SeedId, MoodId: "focus");

        // Act
        using var response = await Client.PostAsJsonAsync("/preparations", new PrepareRequest(target));

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
        Resolver.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task CancelWave_KeepsCurrentAndUpcoming_WhenRestartIsNotConfirmed()
    {
        // Arrange
        var wave = await PlayAsync(new Target("wave"), 0);
        var ready = await PrepareTargetAsync(new Target("wave", MoodId: "focus"));
        var pending = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");

        // Act
        using var cancellation = await Client.DeleteAsync($"/preparations/{ready.PreparationId}");
        var actual = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");

        // Assert
        cancellation.StatusCode.Should().Be(HttpStatusCode.NoContent);
        pending.Should().BeEquivalentTo(wave, options => options.WithStrictOrdering());
        actual.Should().BeEquivalentTo(wave, options => options.WithStrictOrdering());
    }

    [Test]
    public async Task PlayEntry_PreservesOtherPositionsAndRefillsWave_WhenSelectingFromMiddle()
    {
        // Arrange
        var wave = await PlayAsync(new Target("wave"), 0);
        var selected = wave.Upcoming[2];

        // Act
        var next = await PlayAsync(new Target("entry", EntryId: selected.EntryId), wave.Revision);

        // Assert
        next.Current!.Track.TrackId.Should().Be(selected.Track.TrackId);
        next.Previous!.EntryId.Should().Be(wave.Current!.EntryId);
        next.Upcoming.Should().HaveCount(5);
        next.Upcoming.Take(4).Select(e => e.EntryId).Should().Equal(
            wave.Upcoming.Where(e => e.EntryId != selected.EntryId).Select(e => e.EntryId));
        next.Upcoming.Should().NotContain(e => e.Track.TrackId == selected.Track.TrackId);
    }

    [Test]
    public async Task PlayPrevious_ReturnsCurrentToFront_WhenGoingBackInWave()
    {
        // Arrange
        var first = await PlayAsync(new Target("wave"), 0);
        var next = await PlayAsync(new Target("entry", EntryId: first.Upcoming[0].EntryId), first.Revision);

        // Act
        var back = await PlayAsync(new Target("previous"), next.Revision);

        // Assert
        back.Current!.Track.TrackId.Should().Be(first.Current!.Track.TrackId);
        back.Upcoming[0].Track.TrackId.Should().Be(next.Current!.Track.TrackId);
        back.WaveActive.Should().BeTrue();
    }

    [Test]
    public async Task Shuffle_PreservesAllEntriesAndCurrentTrack_WhenManualEntriesRepeat()
    {
        var wave = await PlayAsync(new Target("wave"), 0);
        var next = await PlayAsync(new Target("entry", EntryId: wave.Upcoming[0].EntryId), wave.Revision);
        var manual = await EnqueueAsync(next.Revision, VideoId);
        var original = await EnqueueAsync(manual.Revision, VideoId);

        using var response = await Client.PostAsync($"/queue/shuffle?revision={original.Revision}", null);
        var shuffled = await ReadQueueAsync(response);

        shuffled.Current.Should().BeEquivalentTo(original.Current);
        shuffled.Previous.Should().BeEquivalentTo(original.Previous);
        shuffled.Revision.Should().Be(original.Revision + 1);
        shuffled.Upcoming.Should().BeEquivalentTo(original.Upcoming);
        shuffled.Upcoming.Select(entry => entry.EntryId).Should().NotEqual(original.Upcoming.Select(entry => entry.EntryId));
        shuffled.Upcoming.Count(entry => entry.Origin == "manual").Should().Be(2);
    }

    [Test]
    public async Task Shuffle_RejectsStaleRevision_AfterAnotherDeviceEditedQueue()
    {
        var wave = await PlayAsync(new Target("wave"), 0);
        var changed = await EnqueueAsync(wave.Revision, VideoId);

        using var stale = await Client.PostAsync($"/queue/shuffle?revision={wave.Revision}", null);

        await AssertProblemAsync(stale, HttpStatusCode.Conflict, "queue_changed");
        var actual = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        actual.Should().BeEquivalentTo(changed, options => options.WithStrictOrdering());
    }

    [Test]
    public async Task ReduceSimilar_PreservesUpcomingTracks_UntilPlayerConfirmsTransition()
    {
        // Arrange
        var queued = await EnqueueAsync(0, VideoId);
        var wave = await PlayAsync(new Target("wave"), queued.Revision);

        // Act
        var feedback = await ReduceAsync(wave);

        // Assert
        feedback.Queue.Current!.EntryId.Should().Be(wave.Current!.EntryId);
        feedback.Queue.Upcoming.Should().BeEquivalentTo(wave.Upcoming, options => options.WithStrictOrdering());
    }

    [Test]
    public async Task UndoFeedback_PreservesNewTrack_AfterPlaybackContinues()
    {
        var wave = await PlayAsync(new Target("wave"), 0);
        var feedback = await ReduceAsync(wave);
        var next = await PlayAsync(new Target("entry", EntryId: wave.Upcoming[0].EntryId), feedback.Queue.Revision);

        var restored = await UndoAsync(feedback.FeedbackId, next.Revision);

        restored.Current.Should().BeEquivalentTo(next.Current);
        restored.Upcoming.Should().BeEquivalentTo(next.Upcoming, options => options.WithStrictOrdering());
    }

    [Test]
    public async Task UndoFeedback_PreservesNewOrder_WhenUpcomingEntryWasMoved()
    {
        // Arrange
        var wave = await PlayAsync(new Target("wave"), 0);
        var feedback = await ReduceAsync(wave);
        var inserted = wave.Upcoming[0];
        using var move = await Client.PatchAsJsonAsync(
            $"/queue/entries/{inserted.EntryId}?revision={feedback.Queue.Revision}", new MoveRequest(null));
        var moved = await ReadQueueAsync(move);

        // Act
        var restored = await UndoAsync(feedback.FeedbackId, moved.Revision);

        // Assert
        moved.Upcoming[^1].EntryId.Should().Be(inserted.EntryId);
        restored.Upcoming.Should().BeEquivalentTo(moved.Upcoming, options => options.WithStrictOrdering());
    }

    [Test]
    public async Task UndoFeedback_ReturnsNotFound_ForAnotherGuest()
    {
        // Arrange
        var wave = await PlayAsync(new Target("wave"), 0);
        var feedback = await ReduceAsync(wave);
        StartNewSession();

        // Act
        using var response = await Client.DeleteAsync($"/queue/feedback/{feedback.FeedbackId}?revision=0");

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.NotFound, "not_found");
        var other = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        other!.Revision.Should().Be(0);
        other.Upcoming.Should().BeEmpty();
    }

    [Test]
    public async Task ReduceSimilar_ReturnsConflict_WhenManualAdditionChangedRevision()
    {
        // Arrange
        var wave = await PlayAsync(new Target("wave"), 0);
        var changed = await EnqueueAsync(wave.Revision, VideoId);

        // Act
        using var response = await PostFeedbackAsync(wave.Current!.EntryId, wave.Revision);

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.Conflict, "queue_changed");
        var actual = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        actual.Should().BeEquivalentTo(changed, options => options.WithStrictOrdering());
    }

    [Test]
    public async Task ReduceSimilar_ReturnsConflict_WhenEntryIsNoLongerCurrent()
    {
        // Arrange
        var wave = await PlayAsync(new Target("wave"), 0);
        var next = await PlayAsync(new Target("entry", EntryId: wave.Upcoming[0].EntryId), wave.Revision);

        // Act
        using var response = await PostFeedbackAsync(wave.Current!.EntryId, next.Revision);

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.Conflict, "queue_changed");
    }

    [Test]
    public async Task ActivateEntry_ReturnsConflictEvenWithFreshRevision_WhenFeedbackChangedPreparationRevision()
    {
        // Arrange
        var wave = await PlayAsync(new Target("wave"), 0);
        var ready = await PrepareTargetAsync(new Target("entry", EntryId: wave.Upcoming[0].EntryId));
        var feedback = await ReduceAsync(wave);

        // Act
        using var stale = await ActivateAsync(ready, wave.Revision);
        using var retry = await ActivateAsync(ready, feedback.Queue.Revision);

        // Assert
        await AssertProblemAsync(stale, HttpStatusCode.Conflict, "queue_changed");
        await AssertProblemAsync(retry, HttpStatusCode.Conflict, "queue_changed");
        var actual = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        actual.Should().BeEquivalentTo(feedback.Queue, options => options.WithStrictOrdering());
    }

    [Test]
    public async Task StartWave_FollowsTheFirstMusicSelection_WhenNoTrackWasPlaying()
    {
        var queue = await PlayAsync(new Target("track", VideoId), 0);

        queue.Current!.Origin.Should().Be("manual");
        queue.WaveActive.Should().BeTrue();
        Search.Query.Should().Be(VideoId);
        queue.Upcoming.Should().OnlyContain(entry => entry.Origin == "wave");
    }

    [Test]
    public async Task StartWave_UsesMoodSearch_WithoutSelectingAnUncertainRecording()
    {
        var queue = await PlayAsync(new Target("wave", MoodId: "evening"), 0);

        Search.Query.Should().Contain("DJ set");
        queue.Current!.Track.Kind.Should().Be(TrackKinds.Mix);
        queue.Upcoming.Should().NotContain(entry => entry.Track.Kind == TrackKinds.Uncertain);
    }

    [Test]
    public async Task StartWave_UsesLikedTrackForRadio_WithoutListeningHistory()
    {
        var request = new PrepareRequest(new Target("wave"), LikedTrackIds: [VideoId]);

        using var response = await Client.PostAsJsonAsync("/preparations", request);
        var ready = await response.Content.ReadFromJsonAsync<Preparation>();

        ready!.Track.TrackId.Should().Be(VideoId);
        Search.Query.Should().Be(VideoId);
    }

    [Test]
    public async Task StartWave_TriesAnotherRecommendation_WhenTheAutomaticFirstTrackIsUnavailable()
    {
        Resolver.FirstFailure = new YouTubeException(YouTubeErrorCode.AudioUnavailable);
        var manual = await EnqueueAsync(0, VideoId);

        var queue = await PlayAsync(new Target("wave"), manual.Revision);

        Resolver.RequestCount.Should().Be(2);
        queue.Current!.Track.TrackId.Should().NotBe(Search.Query);
        queue.Upcoming[0].EntryId.Should().Be(manual.Upcoming[0].EntryId);
        queue.Upcoming.Should().NotContain(entry => entry.Track.TrackId == queue.Current.Track.TrackId);
    }

    [Test]
    public async Task StartWave_KeepsUserChoice_WhenTheSeedIsUnavailable()
    {
        Resolver.FirstFailure = new YouTubeException(YouTubeErrorCode.AudioUnavailable);
        var request = new PrepareRequest(new Target("wave", VideoId));

        using var response = await Client.PostAsJsonAsync("/preparations", request);

        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "unavailable");
        Resolver.RequestCount.Should().Be(1);
    }

    [Test]
    public async Task StartWave_TriesAnotherRecommendation_WhenTheFirstMixPrefixIsTruncated()
    {
        Cdn.LongMix = true;
        Cdn.TruncateOnRequest = 1;

        var queue = await PlayAsync(new Target("wave", MoodId: "evening"), 0);

        Resolver.RequestCount.Should().Be(2);
        Cdn.RequestCount.Should().Be(2);
        queue.Current!.Track.TrackId.Should().NotBe(MixId).And.Be(Resolver.VideoId);
        queue.Upcoming.Should().NotContain(item => item.Track.TrackId == MixId);
    }

    [TestCase(MixId, 1)]
    [TestCase(null, 2)]
    public async Task StartWave_TriesOneAlternativeOnlyForAutomaticStarts_WhenCdnIgnoresRange(
        string? trackId, int attempts)
    {
        Cdn.LongMix = true;
        Cdn.IgnoreRange = true;
        var target = trackId is null ? new Target("wave", MoodId: "evening") : new Target("wave", trackId);

        using var response = await Client.PostAsJsonAsync("/preparations", new PrepareRequest(target));
        var queue = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");

        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "media_unavailable");
        Resolver.RequestCount.Should().Be(attempts);
        Cdn.RequestCount.Should().Be(attempts);
        queue!.Revision.Should().Be(0);
        queue.Current.Should().BeNull();
    }

    [Test]
    public async Task PlayEntry_ReusesOldestTrackOnlyAfterExhaustion_WhenRadioFails()
    {
        Search.Failure = new YouTubeException(YouTubeErrorCode.ProviderUnavailable);
        var queue = await PlayAsync(new Target("wave", VideoId), 0);
        var ids = new List<string> { queue.Current!.Track.TrackId };

        for (var i = 0; i < 10; i++)
        {
            var entry = queue.Upcoming.First();
            queue = await PlayAsync(new Target("entry", EntryId: entry.EntryId), queue.Revision);
            ids.Add(queue.Current!.Track.TrackId);
        }

        ids.Take(9).Should().OnlyHaveUniqueItems();
        ids[9].Should().Be(ids[0]);
        queue.Upcoming.Should().NotBeEmpty();
    }

    [Test]
    public async Task PlayEntry_OmitsRemovedAndDislikedTracks_WhenRefilling()
    {
        var queue = await PlayAsync(new Target("wave", VideoId), 0);
        var removed = queue.Upcoming[0];
        using var response = await Client.DeleteAsync($"/queue/entries/{removed.EntryId}?revision={queue.Revision}");
        var feedback = await ReduceAsync(await ReadQueueAsync(response));
        var disliked = feedback.Queue.Current!;

        var next = await PlayAsync(new Target("entry", EntryId: feedback.Queue.Upcoming[0].EntryId), feedback.Queue.Revision);

        next.Upcoming.Should().HaveCount(5);
        next.Upcoming.Should().NotContain(item => item.Track.TrackId == removed.Track.TrackId
            || item.Track.TrackId == disliked.Track.TrackId);
    }

    private async Task<Preparation> PrepareTargetAsync(Target target, string? sourceId = null)
    {
        using var response = await Client.PostAsJsonAsync("/preparations", new PrepareRequest(target, sourceId));
        response.StatusCode.Should().Be(HttpStatusCode.Created);

        return (await response.Content.ReadFromJsonAsync<Preparation>())!;
    }

    private async Task<PlaybackQueue> PlayAsync(Target target, long revision, string? sourceId = null)
    {
        var ready = await PrepareTargetAsync(target, sourceId);
        using var response = await ActivateAsync(ready, revision);

        return await ReadQueueAsync(response);
    }

    private async Task<PlaybackQueue> EnqueueAsync(long revision, string trackId)
    {
        var request = new EnqueueRequest(trackId, "last", "yt_" + trackId);
        using var response = await Client.PostAsJsonAsync($"/queue/entries?revision={revision}", request);

        return await ReadQueueAsync(response);
    }

    private Task<HttpResponseMessage> PostFeedbackAsync(string entryId, long revision) =>
        Client.PostAsJsonAsync($"/queue/feedback?revision={revision}", new FeedbackRequest(entryId, "less_like_this"));

    private async Task<Feedback> ReduceAsync(PlaybackQueue wave)
    {
        using var response = await PostFeedbackAsync(wave.Current!.EntryId, wave.Revision);
        response.StatusCode.Should().Be(HttpStatusCode.Created);

        return (await response.Content.ReadFromJsonAsync<Feedback>())!;
    }

    private async Task<PlaybackQueue> UndoAsync(Guid feedbackId, long revision)
    {
        using var response = await Client.DeleteAsync($"/queue/feedback/{feedbackId}?revision={revision}");

        return await ReadQueueAsync(response);
    }

    private static async Task<PlaybackQueue> ReadQueueAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        return (await response.Content.ReadFromJsonAsync<PlaybackQueue>())!;
    }
}
