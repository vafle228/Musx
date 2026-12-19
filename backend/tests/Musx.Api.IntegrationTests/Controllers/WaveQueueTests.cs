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

    [TestCase(false)]
    [TestCase(true)]
    public async Task RefreshWave_KeepsManualAndMovedPositions_WhenModeOrSessionChanges(bool afterSilence)
    {
        var wave = await PlayAsync(new Target("wave"), 0);
        var current = wave.Current!;
        var first = new PlaySample(0, current.Track.TrackId, current.SourceId, Clock.Now, 5000, 5000,
            wave.CurrentPreparationId);
        using var heard = await Client.PutAsJsonAsync($"/queue/plays/{Guid.NewGuid()}", first);
        heard.EnsureSuccessStatusCode();
        var manual = await EnqueueAsync(wave.Revision, "0QfZTKO-cpw");
        var moved = manual.Upcoming.Last(item => item.Origin == "wave");
        using var move = await Client.PatchAsJsonAsync(
            $"/queue/entries/{moved.EntryId}?revision={manual.Revision}", new MoveRequest(manual.Upcoming[1].EntryId));
        var edited = await ReadQueueAsync(move);
        var removed = edited.Upcoming[2];
        using var delete = await Client.DeleteAsync($"/queue/entries/{removed.EntryId}?revision={edited.Revision}");
        var before = await ReadQueueAsync(delete);
        var old = before.Upcoming.First(item => item.Origin == "wave" && !item.Pinned);
        if (afterSilence)
            Clock.Now = Clock.Now.AddHours(2);

        using var preload = await Client.PostAsJsonAsync("/preparations",
            new PrepareRequest(new Target("entry", EntryId: old.EntryId), Preload: true));
        var ready = (await preload.Content.ReadFromJsonAsync<Preparation>())!;

        using var changed = afterSilence
            ? await Client.PostAsJsonAsync($"/queue/refresh?revision={before.Revision}", new RefreshWave())
            : await Client.PatchAsJsonAsync($"/settings?revision={before.Revision}",
                new { recommendations = new { balance = "discovery" } });
        changed.EnsureSuccessStatusCode();
        var after = afterSilence
            ? (await changed.Content.ReadFromJsonAsync<PlaybackQueue>())!
            : (await changed.Content.ReadFromJsonAsync<WaveSettings>())!.Queue;
        using var stale = await ActivateAsync(ready, after.Revision);

        after.WaveMode.Should().Be(afterSilence ? WaveModes.Balanced : WaveModes.Discovery);
        after.Current.Should().BeEquivalentTo(before.Current);
        after.CurrentPreparationId.Should().Be(before.CurrentPreparationId);
        after.Upcoming[1].Pinned.Should().BeTrue();
        after.Upcoming[1].EntryId.Should().Be(moved.EntryId);
        after.Upcoming.Should().NotContain(item => item.Track.TrackId == removed.Track.TrackId);
        after.Upcoming.Should().NotContain(item => item.EntryId == old.EntryId);
        var manualIndex = Array.FindIndex(before.Upcoming, item => item.Origin == "manual");
        after.Upcoming[manualIndex].EntryId.Should().Be(before.Upcoming[manualIndex].EntryId);
        await AssertProblemAsync(stale, HttpStatusCode.Conflict, "queue_changed");
    }

    [Test]
    public async Task ChangeMode_KeepsTheYouTubeList_AndReplacesOnlyItsAutomaticContinuation()
    {
        var playlist = await PlayAsync(new Target("list", ListId: "youtube"), 0);
        var changed = await ChangeModeAsync(playlist, WaveModes.Discovery);
        var continued = await AdvanceAsync(changed);

        var refreshed = await ChangeModeAsync(continued, WaveModes.Familiar);
        var radio = refreshed;
        foreach (var entry in refreshed.Upcoming)
        {
            radio = await AdvanceAsync(radio);
            radio.Current!.Track.TrackId.Should().Be(entry.Track.TrackId);
        }

        changed.Upcoming.Should().BeEquivalentTo(playlist.Upcoming, options => options.WithStrictOrdering());
        continued.Current!.Track.TrackId.Should().Be(playlist.Upcoming[0].Track.TrackId);
        continued.Current.Category.Should().BeNull();
        continued.Current.Explicit.Should().BeFalse();
        refreshed.Upcoming.Should().HaveCount(5);
        refreshed.Upcoming.Take(4).Should().BeEquivalentTo(playlist.Upcoming.Skip(1), options => options.WithStrictOrdering());
        refreshed.Upcoming.Take(4).Should().OnlyContain(item => item.Origin == "list" && item.Category == null);
        refreshed.Upcoming[^1].Origin.Should().Be("wave");
        refreshed.Upcoming[^1].EntryId.Should().NotBe(continued.Upcoming[^1].EntryId);
        radio.Current!.Category.Should().Be(WaveCategories.New);
        radio.Upcoming.Should().NotBeEmpty().And.OnlyContain(entry => entry.Origin == "wave");
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ChangeMode_SpacesArtistsInPlaybackOrder_WhenTheThirdTrackIsFixed(bool manual)
    {
        // Звучит Artist. У обеих групп остаётся по одной песне для первых двух мест.
        const string FixedId = "guestwave04";
        Search.Results =
        [
            new(SeedId, "Вечер", "Artist", TimeSpan.FromMinutes(3), TrackKinds.Music),
            new("guestwave03", "Утро", "Nova", TimeSpan.FromMinutes(3), TrackKinds.Music),
            new(FixedId, "День", "Nova", TimeSpan.FromMinutes(3), TrackKinds.Music)
        ];
        var wave = await PlayAsync(new Target("wave", VideoId), 0);
        var queue = manual ? await EnqueueAsync(wave.Revision, FixedId) : wave;
        var third = queue.Upcoming.Single(entry => entry.Track.TrackId == FixedId);
        var before = queue.Upcoming.Where(entry => entry != third).ElementAt(2);
        using var move = await Client.PatchAsJsonAsync($"/queue/entries/{third.EntryId}?revision={queue.Revision}",
            new MoveRequest(before.EntryId));
        var edited = await ReadQueueAsync(move);

        var refreshed = await ChangeModeAsync(edited, WaveModes.Discovery);

        refreshed.Upcoming[2].EntryId.Should().Be(third.EntryId);
        refreshed.Upcoming.Take(3).Select(entry => entry.Track.Artist).Should().Equal("Nova", "Artist", "Nova");
        refreshed.Upcoming.Should().ContainSingle(entry => entry.Track.TrackId == FixedId);
    }

    [Test]
    public async Task ChangeMode_OmitsRemovedManualTrack_EvenWhenItIsTheOnlyLike()
    {
        const string Removed = "0QfZTKO-cpw";
        var wave = await PlayAsync(new Target("wave"), 0);
        var manual = await EnqueueAsync(wave.Revision, Removed);
        var entry = manual.Upcoming.Single(item => item.Origin == "manual");
        using var delete = await Client.DeleteAsync($"/queue/entries/{entry.EntryId}?revision={manual.Revision}");
        var before = await ReadQueueAsync(delete);

        using var changed = await Client.PatchAsJsonAsync($"/settings?revision={before.Revision}",
            new { recommendations = new { balance = "familiar" }, likedTrackIds = new[] { Removed } });
        changed.EnsureSuccessStatusCode();
        var settings = (await changed.Content.ReadFromJsonAsync<WaveSettings>())!;

        settings.Queue.Upcoming.Should().NotContain(item => item.Track.TrackId == Removed);
    }

    [Test]
    public async Task ChangeMode_RejectsStaleUpdate_AndKeepsTheNewModeOnRestart()
    {
        var patch = new { recommendations = new { balance = "familiar" } };
        using var changed = await Client.PatchAsJsonAsync("/settings?revision=0", patch);
        changed.EnsureSuccessStatusCode();
        var settings = (await changed.Content.ReadFromJsonAsync<WaveSettings>())!;
        var queue = await PlayAsync(new Target("wave"), settings.Queue.Revision);

        using var stale = await Client.PatchAsJsonAsync("/settings?revision=0",
            new { recommendations = new { balance = "discovery" } });
        var current = (await Client.GetFromJsonAsync<PlaybackQueue>("/queue"))!;

        await AssertProblemAsync(stale, HttpStatusCode.Conflict, "queue_changed");
        current.Revision.Should().Be(queue.Revision);
        current.WaveMode.Should().Be(WaveModes.Familiar);
        current.Current!.Track.TrackId.Should().Be(queue.Current!.Track.TrackId);
    }

    [TestCase("invalid")]
    [TestCase("")]
    [TestCase(null)]
    public async Task ChangeMode_RejectsInvalidMode_WithoutChangingTheQueue(string? balance)
    {
        using var response = await Client.PatchAsJsonAsync("/settings?revision=0", new { recommendations = new { balance } });

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
        var queue = (await Client.GetFromJsonAsync<PlaybackQueue>("/queue"))!;
        queue.WaveMode.Should().Be(WaveModes.Balanced);
        queue.Revision.Should().Be(0);
    }

    [Test]
    public async Task ChangeMode_LeavesNewerEditIntact_WhenRadioReturnsLate()
    {
        Search.Results = [];
        var wave = await PlayAsync(new Target("wave"), 0);
        Search.Pending = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        Search.Resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var changing = Client.PatchAsJsonAsync($"/settings?revision={wave.Revision}",
            new { recommendations = new { balance = "discovery" } });
        await Search.Pending.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var edited = await EnqueueAsync(wave.Revision, VideoId);
        Search.Resume.SetResult();
        using var conflict = await changing;

        await AssertProblemAsync(conflict, HttpStatusCode.Conflict, "queue_changed");
        var actual = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        actual.Should().BeEquivalentTo(edited, options => options.WithStrictOrdering());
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

    [TestCase("balanced", false)]
    [TestCase("familiar", true)]
    [TestCase("discovery", false)]
    public async Task StartWave_UsesLikedTrackForRadio_ButSelectsFirstTrackByMode(string mode, bool startWithLike)
    {
        using var changed = await Client.PatchAsJsonAsync("/settings?revision=0",
            new { recommendations = new { balance = mode } });
        changed.EnsureSuccessStatusCode();
        var request = new PrepareRequest(new Target("wave"), LikedTrackIds: [VideoId]);

        using var response = await Client.PostAsJsonAsync("/preparations", request);
        var ready = await response.Content.ReadFromJsonAsync<Preparation>();

        (ready!.Track.TrackId == VideoId).Should().Be(startWithLike);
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
    public async Task PlayEntry_StopsAfterExhaustion_WhenAllTracksAreSkippedAndRadioFails()
    {
        Search.Failure = new YouTubeException(YouTubeErrorCode.ProviderUnavailable);
        var queue = await PlayAsync(new Target("wave", VideoId), 0);
        var ids = new List<string> { queue.Current!.Track.TrackId };

        while (queue.Upcoming.Length > 0 && ids.Count < 12)
        {
            var current = queue.Current!;
            var sample = new PlaySample(0, current.Track.TrackId, current.SourceId, Clock.Now, 5000, 5000,
                queue.CurrentPreparationId);
            using var saved = await Client.PutAsJsonAsync($"/queue/plays/{Guid.NewGuid()}", sample);
            saved.EnsureSuccessStatusCode();
            Clock.Now = Clock.Now.AddSeconds(5);
            var entry = queue.Upcoming.First();
            var target = new Target("entry", EntryId: entry.EntryId);
            using var prepared = await Client.PostAsJsonAsync("/preparations",
                new PrepareRequest(target, SkippedEntryId: current.EntryId, AdvanceCount: 1));
            prepared.EnsureSuccessStatusCode();
            var ready = await prepared.Content.ReadFromJsonAsync<Preparation>();
            using var active = await ActivateAsync(ready!, queue.Revision);
            queue = await ReadQueueAsync(active);
            ids.Add(queue.Current!.Track.TrackId);
        }

        ids.Should().HaveCount(9).And.OnlyHaveUniqueItems();
        queue.Upcoming.Should().BeEmpty();
        queue.WaveExhausted.Should().BeTrue();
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

    private async Task<PlaybackQueue> AdvanceAsync(PlaybackQueue queue)
    {
        var target = new Target("entry", EntryId: queue.Upcoming[0].EntryId);
        using var prepared = await Client.PostAsJsonAsync("/preparations", new PrepareRequest(target, AdvanceCount: 1));
        prepared.EnsureSuccessStatusCode();
        var ready = (await prepared.Content.ReadFromJsonAsync<Preparation>())!;
        using var activation = await ActivateAsync(ready, queue.Revision);

        return await ReadQueueAsync(activation);
    }

    private async Task<PlaybackQueue> ChangeModeAsync(PlaybackQueue queue, string mode)
    {
        using var changed = await Client.PatchAsJsonAsync($"/settings?revision={queue.Revision}",
            new SettingsPatch(new RecommendationSettings(mode)));
        changed.EnsureSuccessStatusCode();

        return (await changed.Content.ReadFromJsonAsync<WaveSettings>())!.Queue;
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
