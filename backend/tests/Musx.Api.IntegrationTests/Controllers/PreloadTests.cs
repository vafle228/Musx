using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Core.Playback;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class PreloadTests : PlaybackFixture
{
    private const string DiscoveryId = "newtrack001";

    [Test]
    public async Task ActivatePreload_ReusesTicketsAndRefillsWave_WhenTwoEntriesWerePreparedTogether()
    {
        var queue = await StartAsync();
        Search.Results = [new(DiscoveryId, "Трек", "Новый артист", TimeSpan.FromMinutes(3), TrackKinds.Music)];
        var first = await PreloadAsync(queue.Upcoming[0]);
        var second = await PreloadAsync(queue.Upcoming[1]);
        var before = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        Search.Failure = new InvalidOperationException();
        Resolver.Failure = new InvalidOperationException();

        using var play = await ConfirmAsync(first, queue.Revision, queue.Current!.EntryId, 1);
        var next = await ReadQueueAsync(play);
        using var advance = await ConfirmAsync(second, next.Revision, null, 1);
        var actual = await ReadQueueAsync(advance);

        before.Should().BeEquivalentTo(queue, options => options.WithStrictOrdering());
        next.Upcoming.Should().Contain(entry => entry.Track.TrackId == DiscoveryId);
        actual.Current!.EntryId.Should().Be(second.PreparationId);
        actual.Current.Track.TrackId.Should().Be(queue.Upcoming[1].Track.TrackId);
        actual.Previous!.EntryId.Should().Be(first.PreparationId);
        actual.Upcoming.Should().HaveCount(5);
        actual.Revision.Should().Be(queue.Revision + 2);
        Resolver.RequestCount.Should().Be(3);
    }

    [Test]
    public async Task Preload_SharesOneRadioAndUsesLateResults_WhenAudioIsReadyFirst()
    {
        var queue = await StartAsync();
        Search.Results = [new(DiscoveryId, "Трек", "Новый артист", TimeSpan.FromMinutes(3), TrackKinds.Music)];
        Search.Pending = new TaskCompletionSource<CancellationToken>();
        Search.Resume = new TaskCompletionSource();
        var deadline = TimeSpan.FromSeconds(3);

        var tickets = new List<Preparation>();
        foreach (var entry in queue.Upcoming)
            tickets.Add(await PreloadAsync(entry).WaitAsync(deadline));
        using var play = await ActivateAsync(tickets[0], queue.Revision).WaitAsync(deadline);
        var next = await ReadQueueAsync(play);
        Search.Resume.SetResult();
        using var advance = await ActivateAsync(tickets[1], next.Revision);
        var actual = await ReadQueueAsync(advance);

        Search.RequestCount.Should().Be(1);
        Search.Query.Should().Be(queue.Upcoming[0].Track.TrackId);
        next.Upcoming.Should().NotContain(entry => entry.Track.TrackId == DiscoveryId);
        actual.Upcoming.Should().Contain(entry => entry.Track.TrackId == DiscoveryId);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Advance_SkipsOnlyTheAudibleEntry_WhenJumpingOverTwoRecommendations(bool preload)
    {
        var queue = await StartAsync();
        var target = new Target("entry", EntryId: queue.Upcoming[2].EntryId);
        var current = queue.Current!.EntryId;
        var ready = await PrepareTargetAsync(preload
            ? new PrepareRequest(target, Preload: true)
            : new PrepareRequest(target, SkippedEntryId: current, AdvanceCount: 3));

        using var response = preload
            ? await ConfirmAsync(ready, queue.Revision, current, 3)
            : await ActivateAsync(ready, queue.Revision);
        var actual = await ReadQueueAsync(response);
        var unheard = queue.Upcoming[0].Track.TrackId;
        await PrepareTargetAsync(new PrepareRequest(new Target("wave"), LikedTrackIds: [VideoId, unheard]));

        actual.Current!.Track.TrackId.Should().Be(queue.Upcoming[2].Track.TrackId);
        actual.Previous!.EntryId.Should().Be(current);
        actual.Upcoming.Take(2).Should().BeEquivalentTo(queue.Upcoming.Skip(3), options => options.WithStrictOrdering());
        var consumed = queue.Upcoming.Take(3).Select(entry => entry.Track.TrackId).ToArray();
        actual.Upcoming.Should().NotContain(entry => consumed.Contains(entry.Track.TrackId));
        Search.Query.Should().Be(unheard);
    }

    [Test]
    public async Task Advance_UsesPendingRadio_WhenTheLastPreloadExhaustsTheReserve()
    {
        var queue = await StartAsync();
        const int ReserveSize = 9;
        for (var i = 0; i < ReserveSize && queue.Upcoming.Length > 1; i++)
        {
            var ticket = await PreloadAsync(queue.Upcoming[0]);
            using var play = await ConfirmAsync(ticket, queue.Revision, queue.Current!.EntryId, 1);
            queue = await ReadQueueAsync(play);
        }

        Search.Results = [new(DiscoveryId, "Свет", "Мира", TimeSpan.FromMinutes(3), TrackKinds.Music)];
        Search.Pending = new TaskCompletionSource<CancellationToken>();
        Search.Resume = new TaskCompletionSource();
        var last = await PreloadAsync(queue.Upcoming.Single());

        var activation = ConfirmAsync(last, queue.Revision, queue.Current!.EntryId, 1);
        await Search.Pending.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Search.Resume.SetResult();
        using var completed = await activation.WaitAsync(TimeSpan.FromSeconds(3));
        var actual = await ReadQueueAsync(completed);

        actual.Upcoming.Should().ContainSingle(entry => entry.Track.TrackId == DiscoveryId);
    }

    [Test]
    public async Task Advance_KeepsWaveGoing_WhenRepeatedJumpsExhaustTheReserve()
    {
        var queue = await StartAsync();
        var first = await PreloadAsync(queue.Upcoming[^1]);
        using var play = await ConfirmAsync(first, queue.Revision, queue.Current!.EntryId, queue.Upcoming.Length);
        var next = await ReadQueueAsync(play);
        var second = await PreloadAsync(next.Upcoming[^1]);

        using var advance = await ConfirmAsync(second, next.Revision, next.Current!.EntryId, next.Upcoming.Length);
        var actual = await ReadQueueAsync(advance);

        actual.Upcoming.Should().NotBeEmpty();
        actual.Upcoming.Should().NotContain(entry => entry.Track.TrackId == queue.Current.Track.TrackId
            || entry.Track.TrackId == next.Current.Track.TrackId);
    }

    [Test]
    public async Task ActivatePreload_PreservesOtherEntries_WhenSelectingAnExplicitRow()
    {
        var queue = await StartAsync();
        var ready = await PreloadAsync(queue.Upcoming[2]);

        using var response = await ActivateAsync(ready, queue.Revision);
        var actual = await ReadQueueAsync(response);

        actual.Current!.Track.TrackId.Should().Be(queue.Upcoming[2].Track.TrackId);
        actual.Upcoming.Take(4).Should().BeEquivalentTo(
            queue.Upcoming.Where((_, index) => index != 2), options => options.WithStrictOrdering());
    }

    [Test]
    public async Task ActivatePreload_ValidatesCurrentPositionAndRevision_WhenAnotherDeviceInsertsATrack()
    {
        var queue = await StartAsync();
        var ready = await PreloadAsync(queue.Upcoming[0]);
        var request = new EnqueueRequest(VideoId, "next", "yt_" + VideoId);
        using var insert = await Client.PostAsJsonAsync($"/queue/entries?revision={queue.Revision}", request);
        var changed = await ReadQueueAsync(insert);

        using var stale = await ActivateAsync(ready, queue.Revision);
        using var moved = await ConfirmAsync(ready, changed.Revision, null, 1);
        using var mismatch = await ConfirmAsync(ready, changed.Revision, changed.Upcoming[0].EntryId, 2);
        using var retry = await ConfirmAsync(ready, changed.Revision, changed.Current!.EntryId, 2);

        await AssertProblemAsync(stale, HttpStatusCode.Conflict, "queue_changed");
        await AssertProblemAsync(moved, HttpStatusCode.Conflict, "queue_changed");
        await AssertProblemAsync(mismatch, HttpStatusCode.Conflict, "queue_changed");
        var actual = await ReadQueueAsync(retry);
        actual.Current!.EntryId.Should().Be(ready.PreparationId);
        actual.Upcoming.Should().NotContain(entry => entry.EntryId == changed.Upcoming[0].EntryId);
    }

    [Test]
    public async Task ActivatePreload_RejectsMissingEntry_EvenIfAnotherEntryHasTheSameTrack()
    {
        var queue = await StartAsync();
        var selected = queue.Upcoming[0];
        var ready = await PreloadAsync(selected);
        using var deleted = await Client.DeleteAsync($"/queue/entries/{selected.EntryId}?revision={queue.Revision}");
        var updated = await ReadQueueAsync(deleted);
        var request = new EnqueueRequest(selected.Track.TrackId, "next", selected.SourceId);
        using var insert = await Client.PostAsJsonAsync($"/queue/entries?revision={updated.Revision}", request);
        var changed = await ReadQueueAsync(insert);

        using var response = await ActivateAsync(ready, changed.Revision);

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "queue_changed");
    }

    [Test]
    public async Task ActivatePreload_CommitsOnlyOnce_WhenTwoDevicesAdvanceTogether()
    {
        var queue = await StartAsync();
        var first = await PreloadAsync(queue.Upcoming[0]);
        var second = await PreloadAsync(queue.Upcoming[1]);

        var responses = await Task.WhenAll(ConfirmAsync(first, queue.Revision, null, 1),
            ConfirmAsync(second, queue.Revision, null, 2));

        using var winner = responses.Single(response => response.IsSuccessStatusCode);
        using var conflict = responses.Single(response => !response.IsSuccessStatusCode);
        await AssertProblemAsync(conflict, HttpStatusCode.Conflict, "queue_changed");
        var actual = await ReadQueueAsync(winner);
        actual.Previous!.EntryId.Should().Be(queue.Current!.EntryId);
        actual.Revision.Should().Be(queue.Revision + 1);
    }

    [Test]
    public async Task ActivatePreload_ReturnsGone_AtExpirationTime()
    {
        var queue = await StartAsync();
        var ready = await PreloadAsync(queue.Upcoming[0]);
        Clock.Now = ready.ExpiresAt;

        using var response = await ActivateAsync(ready, queue.Revision);

        await AssertProblemAsync(response, HttpStatusCode.Gone, "expired");
    }

    [Test]
    public async Task ActivatePreload_ReturnsNotFound_ForAnotherGuest()
    {
        var queue = await StartAsync();
        var ready = await PreloadAsync(queue.Upcoming[0]);
        StartNewSession();

        using var response = await ActivateAsync(ready, 0);

        await AssertProblemAsync(response, HttpStatusCode.NotFound, "not_found");
    }

    [TestCase("track", true, null, null)]
    [TestCase("entry", true, "skip", null)]
    [TestCase("entry", true, null, 1)]
    [TestCase("track", false, null, 1)]
    [TestCase("entry", false, null, 0)]
    public async Task Prepare_RejectsInvalidOptions_BeforeResolvingAudio(
        string type, bool preload, string? skip, int? count)
    {
        var target = type == "track" ? new Target(type, VideoId) : new Target(type, EntryId: "entry");
        var request = new PrepareRequest(target, SkippedEntryId: skip, Preload: preload, AdvanceCount: count);

        using var response = await Client.PostAsJsonAsync("/preparations", request);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
        Resolver.RequestCount.Should().Be(0);
    }

    [TestCase(true, null, 0)]
    [TestCase(false, "skip", null)]
    [TestCase(false, null, 1)]
    public async Task Activate_RejectsInvalidOptions_WithoutConsumingTicket(bool preload, string? skip, int? count)
    {
        var queue = await StartAsync();
        var request = new PrepareRequest(new Target("entry", EntryId: queue.Upcoming[0].EntryId), Preload: preload);
        var ready = await PrepareTargetAsync(request);

        using var response = await ConfirmAsync(ready, queue.Revision, skip, count);
        using var retry = await ActivateAsync(ready, queue.Revision);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
        retry.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Test]
    public async Task Preload_ReturnsBusyButAllowsForeground_WhenThreeBackgroundSlotsAreTaken()
    {
        var queue = await StartAsync();
        var target = new Target("entry", EntryId: queue.Upcoming[0].EntryId);
        using var shared = Limiter.AttemptAcquire(3);
        using var background = PreloadLimiter.AttemptAcquire(3);

        using var response = await Client.PostAsJsonAsync("/preparations", new PrepareRequest(target, Preload: true));
        var ready = await PrepareTargetAsync(new PrepareRequest(target));

        shared.IsAcquired.Should().BeTrue();
        background.IsAcquired.Should().BeTrue();
        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "busy");
        ready.Track.TrackId.Should().Be(queue.Upcoming[0].Track.TrackId);
        Resolver.RequestCount.Should().Be(2);
    }

    private async Task<PlaybackQueue> StartAsync()
    {
        var ready = await PrepareTargetAsync(new PrepareRequest(new Target("list", ListId: "youtube")));
        using var response = await ActivateAsync(ready, 0);

        return await ReadQueueAsync(response);
    }

    private Task<Preparation> PreloadAsync(Entry entry) =>
        PrepareTargetAsync(new PrepareRequest(new Target("entry", EntryId: entry.EntryId), Preload: true));

    private async Task<Preparation> PrepareTargetAsync(PrepareRequest request)
    {
        using var response = await Client.PostAsJsonAsync("/preparations", request);
        response.StatusCode.Should().Be(HttpStatusCode.Created);

        return (await response.Content.ReadFromJsonAsync<Preparation>())!;
    }

    private Task<HttpResponseMessage> ConfirmAsync(Preparation ready, long revision, string? skip, int? count) =>
        Client.PutAsJsonAsync($"/queue/current?revision={revision}", new Activation(ready.PreparationId, skip, count));

    private static async Task<PlaybackQueue> ReadQueueAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        return (await response.Content.ReadFromJsonAsync<PlaybackQueue>())!;
    }
}
