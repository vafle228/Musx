using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AwesomeAssertions;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class PlaybackResumeTests : AccountFixture
{
    private const string OtherTrack = "jPQ2TD7DK1w";

    [Test]
    public async Task GetQueue_RestoresOrderAndPosition_AfterLoginOnAnotherHost()
    {
        var account = await RegisterAsync();
        var first = await PrepareAndActivateAsync();
        var second = await PrepareTargetAsync(Client, new Target("track", OtherTrack));
        using var activated = await ActivateAsync(second, 1);
        activated.EnsureSuccessStatusCode();
        await RecordAsync(Client, second, Guid.NewGuid(), 0, 41_230);
        var enqueue = new EnqueueRequest(VideoId, "next");
        using var added = await Client.PostAsJsonAsync("/queue/entries?revision=2", enqueue);
        added.EnsureSuccessStatusCode();
        var expected = (await added.Content.ReadFromJsonAsync<PlaybackQueue>())!;

        await using var host = CreateApplication();
        using var phone = host.CreateClient();
        await LoginAsync(phone, account);
        var restored = await ReadQueueAsync(phone);

        restored.Should().BeEquivalentTo(expected with { CurrentMediaExpired = true }, options => options.WithStrictOrdering());
        restored.Revision.Should().Be(3);
        restored.PositionMs.Should().Be(41_230);
        restored.Current!.EntryId.Should().Be(second.PreparationId);
        restored.CurrentPreparationId.Should().Be(second.PreparationId);
        restored.Previous!.EntryId.Should().Be(first.PreparationId);
        restored.WaveActive.Should().BeTrue();
        restored.Upcoming.First().Origin.Should().Be("manual");
        restored.Upcoming.Skip(1).Should().NotBeEmpty();
    }

    [Test]
    public async Task GetQueue_DoesNotRestoreMediaTicketsOrPendingPreparations_OnAnotherHost()
    {
        await RegisterAsync();
        var playing = await PrepareAndActivateAsync();
        var pending = await PrepareAsync();
        await using var host = CreateApplication();
        using var client = CreateClientWithSameSession(host);

        var local = await ReadQueueAsync(Client);
        var restored = await ReadQueueAsync(client);
        using var media = await client.GetAsync(playing.Media.Url);
        using var rejected = await ConfirmAsync(client, pending, 1);

        await AssertProblemAsync(media, HttpStatusCode.Unauthorized, "invalid_ticket");
        await AssertProblemAsync(rejected, HttpStatusCode.NotFound, "not_found");
        local.CurrentMediaExpired.Should().BeFalse();
        restored.CurrentMediaExpired.Should().BeTrue();
        restored.CurrentPreparationId.Should().Be(playing.PreparationId);
        restored.Current!.EntryId.Should().Be(playing.PreparationId);
    }

    [Test]
    public async Task GetQueue_IsolatesAccountsAndGuests_EvenWhenGuestPresentsTheAccountId()
    {
        var owner = await RegisterAsync();
        var playing = await PrepareAndActivateAsync();
        await RecordAsync(Client, playing, Guid.NewGuid(), 0, 15_000);

        await RegisterAsync();
        var other = await ReadQueueAsync(Client);
        Authenticate(owner.Profile.UserId.ToString("N"));
        var guest = await ReadQueueAsync(Client);
        await PrepareAndActivateAsync();
        await using var host = CreateApplication();
        using var client = CreateClientWithSameSession(host);
        var guestAfterRestart = await ReadQueueAsync(client);

        foreach (var empty in new[] { other, guest, guestAfterRestart })
        {
            empty.Revision.Should().Be(0);
            empty.Current.Should().BeNull();
            empty.Upcoming.Should().BeEmpty();
            empty.PositionMs.Should().Be(0);
        }

        Authenticate(owner.AccessToken);
        (await ReadQueueAsync(Client)).PositionMs.Should().Be(15_000);
    }

    [TestCase(0)]
    [TestCase(1)]
    public async Task ActivatePreparation_CommitsOnlyOneTransition_WhenTwoHostsUseTheSameRevision(int revision)
    {
        var account = await RegisterAsync();
        if (revision == 1)
            await PrepareAndActivateAsync();

        await using var host = CreateApplication();
        using var phone = host.CreateClient();
        await LoginAsync(phone, account);
        var first = await PrepareAsync();
        var second = await PrepareTargetAsync(phone, new Target("track", OtherTrack));

        var responses = await Task.WhenAll(ActivateAsync(first, revision), ConfirmAsync(phone, second, revision));

        using var desktopResult = responses[0];
        using var phoneResult = responses[1];
        var statuses = responses.Select(response => response.StatusCode);
        statuses.Should().BeEquivalentTo([HttpStatusCode.OK, HttpStatusCode.Conflict]);
        var conflict = desktopResult.IsSuccessStatusCode ? phoneResult : desktopResult;
        await AssertProblemAsync(conflict, HttpStatusCode.Conflict, "queue_changed");
        var winner = desktopResult.IsSuccessStatusCode ? first : second;
        var queue = await ReadQueueAsync(Client);
        queue.Revision.Should().Be(revision + 1);
        queue.Current!.EntryId.Should().Be(winner.PreparationId);
        queue.CurrentMediaExpired.Should().Be(phoneResult.IsSuccessStatusCode);
        var other = queue with { CurrentMediaExpired = desktopResult.IsSuccessStatusCode };
        (await ReadQueueAsync(phone)).Should().BeEquivalentTo(other, options => options.WithStrictOrdering());
    }

    [Test]
    public async Task RecordPlayback_RestoresTrackMetadata_WhenTheFirstSampleArrivesAfterRestart()
    {
        await RegisterAsync();
        var playing = await PrepareAndActivateAsync();
        await using var host = CreateApplication();
        using var client = CreateClientWithSameSession(host);

        await RecordAsync(client, playing, Guid.NewGuid(), 0, 15_500);

        var history = await client.GetFromJsonAsync<HistoryPage>("/history");
        history!.Items.Should().ContainSingle().Which.Track.Should().BeEquivalentTo(playing.Track);
        (await ReadQueueAsync(client)).PositionMs.Should().Be(15_500);
    }

    [Test]
    public async Task RecordPlayback_IgnoresLateProgressFromFirstDevice_AfterAnotherDeviceResumesTheSameEntry()
    {
        var account = await RegisterAsync();
        var first = await PrepareAndActivateAsync();
        var playId = Guid.NewGuid();
        await RecordAsync(Client, first, playId, 0, 10_000);
        await using var host = CreateApplication();
        using var phone = host.CreateClient();
        await LoginAsync(phone, account);
        var resume = await PrepareTargetAsync(phone, new Target("current"));
        await RecordAsync(Client, first, playId, 1, 25_000);

        using var response = await ConfirmAsync(phone, resume, 1);
        response.EnsureSuccessStatusCode();
        var resumed = (await response.Content.ReadFromJsonAsync<PlaybackQueue>())!;
        await RecordAsync(phone, resume, Guid.NewGuid(), 0, 31_000);
        await RecordAsync(Client, first, playId, 2, 52_000);

        resumed.Current!.EntryId.Should().Be(first.PreparationId);
        resumed.CurrentPreparationId.Should().Be(resume.PreparationId);
        resumed.PositionMs.Should().Be(25_000);
        var latest = await ReadQueueAsync(Client);
        latest.Revision.Should().Be(2);
        latest.PositionMs.Should().Be(31_000);
        var history = await Client.GetFromJsonAsync<HistoryPage>("/history");
        history!.Items.Single(item => item.PlayId == playId).PositionMs.Should().Be(52_000);
    }

    [Test]
    public async Task RecordPlayback_KeepsTheLatestSeek_WhenOlderSamplesAreRetried()
    {
        await RegisterAsync();
        var playing = await PrepareAndActivateAsync();
        var playId = Guid.NewGuid();
        await RecordAsync(Client, playing, playId, 0, 80_000);

        await RecordAsync(Client, playing, playId, 2, 13_000);
        await RecordAsync(Client, playing, playId, 1, 90_000);

        var queue = await ReadQueueAsync(Client);
        queue.Revision.Should().Be(1);
        queue.PositionMs.Should().Be(13_000);
    }

    [Test]
    public async Task RecordPlayback_ResetsOnlyResumePosition_WhenDecoderEndsBeforeCatalogDuration()
    {
        await RegisterAsync();
        var playing = await PrepareAndActivateAsync();
        var playId = Guid.NewGuid();
        var position = playing.Track.Sources[0].DurationMs - 5000;
        await RecordAsync(Client, playing, playId, 0, position);
        var paused = await ReadQueueAsync(Client);
        var finished = new PlaySample(1, VideoId, playing.SourceId, Clock.Now, position, 9000,
            playing.PreparationId, Ended: true);

        using var response = await Client.PutAsJsonAsync($"/history/{playId}", finished);
        response.EnsureSuccessStatusCode();
        await RecordAsync(Client, playing, playId, 0, position);

        paused.PositionMs.Should().Be(position);
        (await ReadQueueAsync(Client)).PositionMs.Should().Be(0);
        var history = await Client.GetFromJsonAsync<HistoryPage>("/history");
        var item = history!.Items.Should().ContainSingle().Which;
        item.PositionMs.Should().Be(position);
        item.ListenedMs.Should().Be(9000);
    }

    [Test]
    public async Task RecordPlayback_PreservesRepeatPosition_WhenPreviousPlayEndsLateOnTheSameTicket()
    {
        await RegisterAsync();
        var playing = await PrepareAndActivateAsync();
        var first = Guid.NewGuid();
        await RecordAsync(Client, playing, first, 0, 175_000);
        var repeat = new PlaySample(0, VideoId, playing.SourceId, Clock.Now.AddSeconds(5),
            5_000, 5_000, playing.PreparationId);

        using var response = await Client.PutAsJsonAsync($"/history/{Guid.NewGuid()}", repeat);
        response.EnsureSuccessStatusCode();
        await RecordAsync(Client, playing, first, 1, 180_000);

        (await ReadQueueAsync(Client)).PositionMs.Should().Be(5_000);
    }

    [Test]
    public async Task RecordPlayback_UpdatesOnlyHistory_WhenLegacyClientOmitsPreparationId()
    {
        await RegisterAsync();
        var playing = await PrepareAndActivateAsync();
        await RecordAsync(Client, playing, Guid.NewGuid(), 0, 35_000);
        var id = Guid.NewGuid();
        var legacy = new
        {
            sample = 0, trackId = VideoId, playing.SourceId, startedAt = Clock.Now,
            positionMs = 23_000, listenedMs = 10_000
        };

        using var response = await Client.PutAsJsonAsync($"/history/{id}", legacy);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await ReadQueueAsync(Client)).PositionMs.Should().Be(35_000);
        var history = await Client.GetFromJsonAsync<HistoryPage>("/history");
        history!.Items.Single(item => item.PlayId == id).PositionMs.Should().Be(23_000);
    }

    [TestCase(OtherTrack)]
    [TestCase(VideoId)]
    public async Task ActivatePreparation_ResetsPosition_WhenStartingANewEntry(string trackId)
    {
        await RegisterAsync();
        var first = await PrepareAndActivateAsync();
        var playId = Guid.NewGuid();
        await RecordAsync(Client, first, playId, 0, 65_000);
        var next = await PrepareTargetAsync(Client, new Target("track", trackId));

        using var response = await ActivateAsync(next, 1);
        response.EnsureSuccessStatusCode();
        await RecordAsync(Client, first, playId, 1, 75_000);

        var queue = await ReadQueueAsync(Client);
        queue.Current!.EntryId.Should().Be(next.PreparationId);
        queue.PositionMs.Should().Be(0);
    }

    private static async Task LoginAsync(HttpClient client, Session account)
    {
        var credentials = new Credentials { Email = account.Profile.Email, Password = Password };
        using var response = await client.PostAsJsonAsync("/session", credentials);
        response.EnsureSuccessStatusCode();
        var token = (await response.Content.ReadFromJsonAsync<Session>())!.AccessToken;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    private static async Task<PlaybackQueue> ReadQueueAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<PlaybackQueue>("/queue"))!;

    private static async Task<Preparation> PrepareTargetAsync(HttpClient client, Target target)
    {
        using var response = await client.PostAsJsonAsync("/preparations", new PrepareRequest(target));
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<Preparation>())!;
    }

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, Preparation preparation, int revision) =>
        client.PutAsJsonAsync($"/queue/current?revision={revision}", new Activation(preparation.PreparationId));

    private async Task RecordAsync(HttpClient client, Preparation playing, Guid playId, int sample, long positionMs)
    {
        var request = new PlaySample(sample, playing.Track.TrackId, playing.SourceId, Clock.Now,
            positionMs, sample * 1000, playing.PreparationId);
        using var response = await client.PutAsJsonAsync($"/history/{playId}", request);
        response.EnsureSuccessStatusCode();
    }
}
