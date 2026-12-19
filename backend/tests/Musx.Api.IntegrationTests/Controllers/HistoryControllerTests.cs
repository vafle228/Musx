using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Core.Playback;
using Musx.Infrastructure.Persistence;
using NUnit.Framework;
using CollectionTrack = Musx.Core.Entities.CollectionTrack;
using Listening = Musx.Core.Entities.Listening;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class HistoryControllerTests : AccountFixture
{
    private PlaySample FirstSample => new(0, VideoId, "yt_" + VideoId, Clock.Now, 0, 0);

    [Test]
    public async Task RecordPlayback_StoresOfflineTimeOnce_WhenBothHostsReceiveTheFirstReportWithoutAQueue()
    {
        var account = await RegisterAsync();
        var download = await PrepareDownloadAsync();
        using var cancel = await Client.DeleteAsync($"/preparations/{download.PreparationId}");
        cancel.EnsureSuccessStatusCode();
        (await GetHistoryAsync()).Items.Should().BeEmpty();
        var report = FirstSample with { Offline = true, Sample = 1, ListenedMs = 25_000, PositionMs = 60_000 };
        var id = Guid.NewGuid();
        Clock.Now = Clock.Now.AddDays(1);
        await using var host = CreateApplication();
        using var phone = CreateClientWithSameSession(host);

        var phoneRequest = phone.PutAsJsonAsync($"/history/{id}", report);
        var desktopRequest = RecordAsync(id, report);
        using var phoneResponse = await phoneRequest;
        using var desktopResponse = await desktopRequest;

        phoneResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);
        desktopResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var item = (await GetHistoryAsync()).Items.Should().ContainSingle().Which;
        item.PlayId.Should().Be(id);
        item.Track.Should().BeEquivalentTo(download.Track);
        item.StartedAt.Should().BeCloseTo(report.StartedAt, TimeSpan.FromMicroseconds(1));
        item.PositionMs.Should().Be(report.PositionMs);
        item.ListenedMs.Should().Be(report.ListenedMs);
        var row = (await ReadSignalsAsync(account)).Should().ContainSingle().Which;
        row.LastSoundAt.Should().Be(item.StartedAt.AddMilliseconds(report.ListenedMs));
        row.EntryId.Should().BeNull();
        (await Client.GetFromJsonAsync<PlaybackQueue>("/queue"))!.Revision.Should().Be(0);
        Resolver.RequestCount.Should().Be(1);
    }

    [Test]
    public async Task RecordPlayback_KeepsLatestOfflinePosition_WhenAnOlderReportArrives()
    {
        await RegisterAsync();
        await PrepareDownloadAsync();
        var id = Guid.NewGuid();
        var first = FirstSample with { Offline = true };
        var latest = first with { Sample = 1, ListenedMs = 25_000, PositionMs = 60_000 };
        using var saved = await RecordAsync(id, latest);
        saved.EnsureSuccessStatusCode();

        using var late = await RecordAsync(id, first);

        late.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var item = (await GetHistoryAsync()).Items.Should().ContainSingle().Which;
        item.PositionMs.Should().Be(latest.PositionMs);
        item.ListenedMs.Should().Be(latest.ListenedMs);
    }

    [Test]
    public async Task RecordPlayback_RejectsOfflineRetry_WhenPositionChangesForTheSameSample()
    {
        await RegisterAsync();
        await PrepareDownloadAsync();
        var id = Guid.NewGuid();
        var report = FirstSample with { Offline = true, Sample = 1, ListenedMs = 25_000, PositionMs = 60_000 };
        using var saved = await RecordAsync(id, report);
        saved.EnsureSuccessStatusCode();

        using var conflict = await RecordAsync(id, report with { PositionMs = 40_000 });

        await AssertProblemAsync(conflict, HttpStatusCode.Conflict, "sample_conflict");
        (await GetHistoryAsync()).Items.Should().ContainSingle().Which.PositionMs.Should().Be(report.PositionMs);
    }

    [Test]
    public async Task RecordPlayback_IsolatesOfflineReports_FromTheActiveTrackOnAnotherDevice()
    {
        await RegisterAsync();
        var playing = await PrepareAndActivateAsync();
        var online = FirstSample with { PreparationId = playing.PreparationId, PositionMs = 5000, ListenedMs = 5000 };
        var playId = Guid.NewGuid();
        using var active = await RecordAsync(playId, online);
        active.EnsureSuccessStatusCode();
        var queue = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        await PrepareDownloadAsync();
        var offline = FirstSample with { Offline = true };
        var id = Guid.NewGuid();

        using var first = await RecordAsync(id, offline);
        using var update = await RecordAsync(id, offline with { Sample = 1, PositionMs = 9000, ListenedMs = 9000 });

        first.StatusCode.Should().Be(HttpStatusCode.NoContent);
        update.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await Client.GetFromJsonAsync<PlaybackQueue>("/queue")).Should().BeEquivalentTo(queue);
        var items = (await GetHistoryAsync()).Items;
        items.Should().HaveCount(2);
        items.Single(row => row.PlayId == id).ListenedMs.Should().Be(9000);
        items.Single(row => row.PlayId == playId).ListenedMs.Should().Be(5000);
    }

    [Test]
    public async Task RecordPlayback_RejectsOfflineReport_WithAnActivePreparationId()
    {
        await RegisterAsync();
        var playing = await PrepareAndActivateAsync();
        await PrepareDownloadAsync();
        var queue = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        var id = Guid.NewGuid();
        var first = FirstSample with { Offline = true };
        var latest = first with { Sample = 1, PositionMs = 9000, ListenedMs = 9000 };
        using var saved = await RecordAsync(id, latest);
        saved.EnsureSuccessStatusCode();
        var invalid = first with { PreparationId = playing.PreparationId, PositionMs = 5000, ListenedMs = 5000 };

        using var response = await RecordAsync(id, invalid);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
        (await GetHistoryAsync()).Items.Should().ContainSingle().Which.ListenedMs.Should().Be(latest.ListenedMs);
        (await Client.GetFromJsonAsync<PlaybackQueue>("/queue")).Should().BeEquivalentTo(queue);
    }

    [Test]
    public async Task RecordPlayback_RejectsOfflineReport_WhenPlayIdBelongsToOnlinePlayback()
    {
        await RegisterAsync();
        var playing = await PrepareAndActivateAsync();
        var online = FirstSample with { PreparationId = playing.PreparationId, PositionMs = 5000, ListenedMs = 5000 };
        var playId = Guid.NewGuid();
        using var active = await RecordAsync(playId, online);
        active.EnsureSuccessStatusCode();
        await PrepareDownloadAsync();
        var queue = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        var offline = FirstSample with { Offline = true, Sample = 1, ListenedMs = 8000 };

        using var collision = await RecordAsync(playId, offline);

        await AssertProblemAsync(collision, HttpStatusCode.Conflict, "sample_conflict");
        (await GetHistoryAsync()).Items.Should().ContainSingle().Which.ListenedMs.Should().Be(online.ListenedMs);
        (await Client.GetFromJsonAsync<PlaybackQueue>("/queue")).Should().BeEquivalentTo(queue);
    }

    [Test]
    public async Task RecordPlayback_GroupsOfflineRepeatsForWave_WhileKeepingBothHistoryItems()
    {
        var account = await RegisterAsync();
        await PrepareDownloadAsync();
        var firstId = Guid.NewGuid();
        var cycle = FirstSample with
        {
            Offline = true, OfflineEntry = new OfflineEntry(firstId, Explicit: true),
            StartedAt = Clock.Now.AddMinutes(-1), ListenedMs = 30_000, PositionMs = 30_000,
            MediaDurationMs = 30_000, Ended = true
        };

        using var first = await RecordAsync(firstId, cycle);
        using var second = await RecordAsync(Guid.NewGuid(), cycle with { StartedAt = cycle.StartedAt.AddSeconds(30) });

        first.StatusCode.Should().Be(HttpStatusCode.NoContent);
        second.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var rows = await ReadSignalsAsync(account);
        rows.Should().HaveCount(2).And.OnlyContain(row => row.Explicit && row.EntryId != null);
        rows.Select(row => row.EntryId).Distinct().Should().ContainSingle();
        var profile = new WaveProfile(rows, [], [], [], Clock.Now);
        profile.CurrentWeight.Should().BeApproximately(0.03, 0.0001);
    }

    [Test]
    public async Task RecordPlayback_RetainsOfflineSkip_WhenFirstReportArrivesAgain()
    {
        var account = await RegisterAsync();
        await PrepareDownloadAsync();
        var id = Guid.NewGuid();
        var entry = new OfflineEntry(id);
        var start = FirstSample with { Offline = true, OfflineEntry = entry };
        using var first = await RecordAsync(id, start);
        first.EnsureSuccessStatusCode();

        using var skipped = await RecordAsync(id, start with { Sample = 1, OfflineEntry = entry with { Skipped = true } });
        using var late = await RecordAsync(id, start);

        skipped.StatusCode.Should().Be(HttpStatusCode.NoContent);
        late.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await ReadSignalsAsync(account)).Should().ContainSingle().Which.Skipped.Should().BeTrue();
    }

    [Test]
    public async Task RecordPlayback_RejectsOfflineEntry_ForOnlinePlayback()
    {
        await RegisterAsync();
        await PrepareAndActivateAsync();
        var sample = FirstSample with { OfflineEntry = new OfflineEntry(Guid.NewGuid(), Explicit: true) };

        using var response = await RecordAsync(Guid.NewGuid(), sample);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
        (await GetHistoryAsync()).Items.Should().BeEmpty();
    }

    [Test]
    public async Task RecordPlayback_RejectsOfflineReport_WithoutADownloadForThisAccount()
    {
        await RegisterAsync();
        await PrepareDownloadAsync();
        await RegisterAsync();
        await PrepareAndActivateAsync();

        using var response = await RecordAsync(Guid.NewGuid(), FirstSample with { Offline = true });

        await AssertProblemAsync(response, HttpStatusCode.NotFound, "not_found");
        (await GetHistoryAsync()).Items.Should().BeEmpty();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task RecordPlayback_RetainsActivationOnAnotherHost_WhenFirstReportArrivesAfterThirtyChanges(bool resume)
    {
        var account = await RegisterAsync();
        var first = await PrepareAndActivateAsync();
        var activationTime = Clock.Now;
        var delayed = FirstSample with
        {
            PreparationId = first.PreparationId, StartedAt = Clock.Now.AddMinutes(1), ListenedMs = 40_000
        };
        var revision = 1;
        if (resume)
        {
            Clock.Now = Clock.Now.AddMinutes(2);
            using var response = await Client.PostAsJsonAsync("/preparations", new PrepareRequest(new Target("current")));
            response.EnsureSuccessStatusCode();
            var prepared = (await response.Content.ReadFromJsonAsync<Preparation>())!;
            using var resumed = await ActivateAsync(prepared, revision++);
            resumed.EnsureSuccessStatusCode();
            using var report = await RecordAsync(Guid.NewGuid(), FirstSample with { PreparationId = prepared.PreparationId });
            report.EnsureSuccessStatusCode();
        }

        Clock.Now = Clock.Now.AddHours(5);
        for (var i = 1; i <= 31; i++)
        {
            Clock.Now = Clock.Now.AddSeconds(2);
            var request = new PrepareRequest(new Target("track", $"otherId{i:0000}"));
            using var response = await Client.PostAsJsonAsync("/preparations", request);
            response.EnsureSuccessStatusCode();
            var ready = (await response.Content.ReadFromJsonAsync<Preparation>())!;
            using var next = await ActivateAsync(ready, revision++);
            next.EnsureSuccessStatusCode();
        }
        await using var host = CreateApplication();
        using var phone = CreateClientWithSameSession(host);
        var playId = Guid.NewGuid();
        var path = $"/history/{playId}";

        using var accepted = await phone.PutAsJsonAsync(path, delayed);
        using var retry = await phone.PutAsJsonAsync(path, delayed);

        accepted.StatusCode.Should().Be(HttpStatusCode.NoContent);
        retry.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var rows = await ReadSignalsAsync(account);
        rows.Should().HaveCount(resume ? 2 : 1);
        var row = rows.Single(item => item.PlayId == playId);
        row.TrackId.Should().Be(VideoId);
        row.EntryId.Should().Be(first.PreparationId);
        row.ActivatedAt.Should().BeCloseTo(activationTime, TimeSpan.FromMicroseconds(1));
        (row.CatalogRecording?.Artist).Should().Be("DAYBLO");
        row.StartedAt.Should().BeCloseTo(delayed.StartedAt, TimeSpan.FromMicroseconds(1));
        row.Explicit.Should().BeTrue();
    }

    [Test]
    public async Task RecordPlayback_PreservesCoverageAndDecodedDuration_WhenTrackEnds()
    {
        var account = await RegisterAsync();
        await PrepareAndActivateAsync();
        var id = Guid.NewGuid();
        var ended = FirstSample with
        {
            ListenedMs = 180_000, PlayedRangesMs = [89_900, 179_900], MediaDurationMs = 179_900, Ended = true
        };

        using var response = await RecordAsync(id, ended);
        using var retry = await RecordAsync(id, ended);
        using var conflict = await RecordAsync(id, ended with { PlayedRangesMs = [0, 179_900] });

        response.EnsureSuccessStatusCode();
        retry.EnsureSuccessStatusCode();
        await AssertProblemAsync(conflict, HttpStatusCode.Conflict, "sample_conflict");
        var row = (await ReadSignalsAsync(account)).Should().ContainSingle().Which;
        row.MediaDurationMs.Should().Be(179_900);
        row.PlayedRangesMs.Should().Equal(89_900, 179_900);
        row.ListenedMs.Should().Be(180_000);
    }

    [Test]
    public async Task GetHistory_RestoresPlayback_AfterLoginOnAnotherApiHost()
    {
        var session = await RegisterAsync();
        var track = await PrepareAndActivateAsync();
        var id = Guid.NewGuid();
        using var saved = await RecordAsync(id, FirstSample);
        saved.StatusCode.Should().Be(HttpStatusCode.NoContent);
        using var logout = await Client.DeleteAsync("/session");
        logout.EnsureSuccessStatusCode();
        using var revoked = await Client.GetAsync("/history");
        await AssertProblemAsync(revoked, HttpStatusCode.Unauthorized, "unauthorized");

        // Новый хост не имеет доступа к кэшу первого плеера.
        await using var anotherHost = CreateApplication();
        using var client = anotherHost.CreateClient();
        var credentials = new Credentials { Email = session.Profile.Email, Password = Password };
        using var login = await client.PostAsJsonAsync("/session", credentials);
        login.EnsureSuccessStatusCode();
        var token = (await login.Content.ReadFromJsonAsync<Session>())!.AccessToken;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var page = await client.GetFromJsonAsync<HistoryPage>("/history");

        var item = page!.Items.Should().ContainSingle().Which;
        item.PlayId.Should().Be(id);
        item.Track.Should().BeEquivalentTo(track.Track);
        item.SourceId.Should().Be(track.SourceId);
        item.StartedAt.Should().BeCloseTo(Clock.Now, TimeSpan.FromMicroseconds(1));
    }

    [Test]
    public async Task RecordPlayback_IsolatesAccounts_EvenForTheSamePlayId()
    {
        var first = await RegisterAsync();
        await PrepareAndActivateAsync();
        var id = Guid.NewGuid();
        using var saved = await RecordAsync(id, FirstSample);
        saved.EnsureSuccessStatusCode();

        await RegisterAsync();
        (await GetHistoryAsync()).Items.Should().BeEmpty();
        using var foreignCursor = await Client.GetAsync($"/history?cursor={id:N}");
        using var foreignTrack = await RecordAsync(id, FirstSample);
        await PrepareAndActivateAsync();
        using var other = await RecordAsync(id, FirstSample with { PositionMs = 15000 });
        other.EnsureSuccessStatusCode();

        await AssertProblemAsync(foreignCursor, HttpStatusCode.BadRequest, "invalid");
        await AssertProblemAsync(foreignTrack, HttpStatusCode.NotFound, "not_found");
        (await GetHistoryAsync()).Items.Should().ContainSingle().Which.PositionMs.Should().Be(15000);
        Authenticate(first.AccessToken);
        (await GetHistoryAsync()).Items.Should().ContainSingle().Which.PositionMs.Should().Be(0);
    }

    [Test]
    public async Task GetHistory_ReturnsEmptyPage_AfterActivationWithoutSound()
    {
        await RegisterAsync();
        await PrepareAndActivateAsync();

        var page = await GetHistoryAsync();

        page.Items.Should().BeEmpty();
        page.NextCursor.Should().BeNull();
    }

    [Test]
    public async Task RecordPlayback_IgnoresRetriesAndOlderSamples_AfterSeek()
    {
        await RegisterAsync();
        await PrepareAndActivateAsync();
        var id = Guid.NewGuid();
        var seek = FirstSample with { Sample = 1, ListenedMs = 3000, PositionMs = 95000 };

        using var first = await RecordAsync(id, seek);
        using var retry = await RecordAsync(id, seek);
        using var late = await RecordAsync(id, FirstSample);

        first.EnsureSuccessStatusCode();
        retry.EnsureSuccessStatusCode();
        late.EnsureSuccessStatusCode();
        var item = (await GetHistoryAsync()).Items.Should().ContainSingle().Which;
        item.ListenedMs.Should().Be(3000);
        item.PositionMs.Should().Be(95000);
    }

    [Test]
    public async Task RecordPlayback_RejectsContradictions_ForAnExistingPlayId()
    {
        await RegisterAsync();
        await PrepareAndActivateAsync();
        var id = Guid.NewGuid();
        var sample = FirstSample with { ListenedMs = 10 };
        using var saved = await RecordAsync(id, sample);
        saved.EnsureSuccessStatusCode();

        using var duplicate = await RecordAsync(id, sample with { PositionMs = 15 });
        using var decrease = await RecordAsync(id, sample with { Sample = 2, ListenedMs = 5 });
        using var changedStart = await RecordAsync(id, sample with { StartedAt = Clock.Now.AddSeconds(1) });
        using var changedTrack = await RecordAsync(id, sample with { TrackId = "jPQ2TD7DK1w", SourceId = "yt_jPQ2TD7DK1w" });

        await AssertProblemAsync(duplicate, HttpStatusCode.Conflict, "sample_conflict");
        await AssertProblemAsync(decrease, HttpStatusCode.Conflict, "sample_conflict");
        await AssertProblemAsync(changedStart, HttpStatusCode.Conflict, "sample_conflict");
        await AssertProblemAsync(changedTrack, HttpStatusCode.Conflict, "sample_conflict");
    }

    [Test]
    public async Task RecordPlayback_KeepsNewestSample_WhenUpdatesRace()
    {
        await RegisterAsync();
        await PrepareAndActivateAsync();
        var id = Guid.NewGuid();

        var writes = Enumerable.Range(0, 6)
            .Select(i => RecordAsync(id, FirstSample with { Sample = i, ListenedMs = i * 1000 }));
        var responses = await Task.WhenAll(writes);

        foreach (var response in responses)
        {
            using (response)
                response.EnsureSuccessStatusCode();
        }

        (await GetHistoryAsync()).Items.Should().ContainSingle().Which.ListenedMs.Should().Be(5000);
    }

    [Test]
    public async Task RecordPlayback_MovesLastSoundOnlyOnProgress_AfterStartPauseSeekAndRetry()
    {
        var session = await RegisterAsync();
        var playing = await PrepareAndActivateAsync();
        var id = Guid.NewGuid();
        var start = FirstSample with { PreparationId = playing.PreparationId, StartedAt = Clock.Now.AddDays(-1) };
        var firstSound = Clock.Now;
        using var first = await RecordAsync(id, start);
        first.EnsureSuccessStatusCode();
        var initial = (await ReadSignalsAsync(session)).Single();

        Clock.Now = Clock.Now.AddSeconds(10);
        var lastSound = Clock.Now;
        var progress = start with { Sample = 1, ListenedMs = 10000, PositionMs = 10000 };
        using var played = await RecordAsync(id, progress);
        played.EnsureSuccessStatusCode();
        Clock.Now = Clock.Now.AddMinutes(20);
        var seek = progress with { Sample = 2, PositionMs = playing.Track.Sources[0].DurationMs, Ended = true };
        using var finished = await RecordAsync(id, seek);
        using var retry = await RecordAsync(id, seek);
        using var conflict = await RecordAsync(id, seek with { Ended = false });

        finished.EnsureSuccessStatusCode();
        retry.EnsureSuccessStatusCode();
        await AssertProblemAsync(conflict, HttpStatusCode.Conflict, "sample_conflict");
        initial.LastSoundAt.Should().BeCloseTo(firstSound, TimeSpan.FromMicroseconds(1));
        var row = (await ReadSignalsAsync(session)).Should().ContainSingle().Which;
        row.LastSoundAt.Should().BeCloseTo(lastSound, TimeSpan.FromMicroseconds(1));
        row.SessionStartedAt.Should().BeNull();
        row.Explicit.Should().BeTrue();
        row.Category.Should().BeNull();
        row.Ended.Should().BeTrue();
        row.ListenedMs.Should().Be(10000);
    }

    [Test]
    public async Task RecordPlayback_PreservesRefreshAfterTwoHours_WhenAnotherHostReportsProgressFirst()
    {
        var session = await RegisterAsync();
        var playing = await PrepareAndActivateAsync();
        var id = Guid.NewGuid();
        var sample = FirstSample with { PreparationId = playing.PreparationId };
        using var first = await RecordAsync(id, sample);
        first.EnsureSuccessStatusCode();
        await using var host = CreateApplication();
        using var phone = CreateClientWithSameSession(host);
        Clock.Now = Clock.Now.AddHours(2);

        var progress = sample with { Sample = 1, ListenedMs = 1500, PositionMs = 1500 };
        using var resumed = await phone.PutAsJsonAsync($"/history/{id}", progress);
        resumed.EnsureSuccessStatusCode();
        var pending = (await Client.GetFromJsonAsync<PlaybackQueue>("/queue"))!;
        using var refresh = await Client.PostAsJsonAsync($"/queue/refresh?revision={pending.Revision}", new RefreshWave());
        refresh.EnsureSuccessStatusCode();
        var active = (await phone.GetFromJsonAsync<PlaybackQueue>("/queue"))!;

        var row = (await ReadSignalsAsync(session)).Should().ContainSingle().Which;
        row.SessionStartedAt.Should().BeCloseTo(Clock.Now, TimeSpan.FromMicroseconds(1));
        pending.WaveRefreshDue.Should().BeTrue();
        active.WaveRefreshDue.Should().BeFalse();
        active.Revision.Should().Be(pending.Revision + 1);
        active.PositionMs.Should().Be(progress.PositionMs);
    }

    [Test]
    public async Task RecordPlayback_KeepsCurrentSession_WhenAnotherDevicePlayedDuringLongPause()
    {
        var session = await RegisterAsync();
        var playing = await PrepareAndActivateAsync();
        var id = Guid.NewGuid();
        var sample = FirstSample with { PreparationId = playing.PreparationId };
        using var first = await RecordAsync(id, sample);
        first.EnsureSuccessStatusCode();
        await using var host = CreateApplication();
        using var phone = CreateClientWithSameSession(host);
        Clock.Now = Clock.Now.AddMinutes(100);
        using var onPhone = await phone.PutAsJsonAsync($"/history/{Guid.NewGuid()}", sample with { StartedAt = Clock.Now });
        onPhone.EnsureSuccessStatusCode();

        Clock.Now = Clock.Now.AddMinutes(80);
        using var resumed = await RecordAsync(id, sample with { Sample = 1, ListenedMs = 15000 });
        var queue = (await Client.GetFromJsonAsync<PlaybackQueue>("/queue"))!;

        resumed.EnsureSuccessStatusCode();
        var rows = await ReadSignalsAsync(session);
        rows.Should().HaveCount(2).And.OnlyContain(row => row.SessionStartedAt == null);
        queue.WaveRefreshDue.Should().BeFalse();
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task RecordPlayback_StoresSkipOnce_WhenFirstSampleRacesTransitionOnAnotherHost(bool reportFirst)
    {
        var session = await RegisterAsync();
        var playing = await PrepareAndActivateAsync();
        var queue = (await Client.GetFromJsonAsync<PlaybackQueue>("/queue"))!;
        var target = new Target("entry", EntryId: queue.Upcoming[0].EntryId);
        var request = new PrepareRequest(target, SkippedEntryId: playing.PreparationId, AdvanceCount: 1);
        using var prepared = await Client.PostAsJsonAsync("/preparations", request);
        prepared.EnsureSuccessStatusCode();
        var next = (await prepared.Content.ReadFromJsonAsync<Preparation>())!;
        await using var host = CreateApplication();
        using var phone = CreateClientWithSameSession(host);
        var id = Guid.NewGuid();
        var first = FirstSample with { PreparationId = playing.PreparationId, ListenedMs = 5000 };
        if (reportFirst)
        {
            using var saved = await phone.PutAsJsonAsync($"/history/{id}", first);
            saved.EnsureSuccessStatusCode();
        }

        using var switched = await ActivateAsync(next, queue.Revision);
        switched.EnsureSuccessStatusCode();
        using var late = await phone.PutAsJsonAsync($"/history/{id}", first);

        late.EnsureSuccessStatusCode();
        var row = (await ReadSignalsAsync(session)).Should().ContainSingle().Which;
        row.EntryId.Should().Be(playing.PreparationId);
        row.Skipped.Should().BeTrue();
        row.Explicit.Should().BeTrue();
        row.ListenedMs.Should().Be(5000);
    }

    [Test]
    public async Task RecordPlayback_CountsAutomaticCategoryOnce_AcrossResumeAndRepeat()
    {
        var session = await RegisterAsync();
        using var prepared = await Client.PostAsJsonAsync("/preparations", new PrepareRequest(new Target("wave")));
        prepared.EnsureSuccessStatusCode();
        var first = (await prepared.Content.ReadFromJsonAsync<Preparation>())!;
        using var start = await ActivateAsync(first, 0);
        start.EnsureSuccessStatusCode();
        var sample = new PlaySample(0, first.Track.TrackId, first.SourceId, Clock.Now, 35000, 35000, first.PreparationId);
        using var saved = await RecordAsync(Guid.NewGuid(), sample);
        saved.EnsureSuccessStatusCode();

        using var resume = await Client.PostAsJsonAsync("/preparations", new PrepareRequest(new Target("current")));
        resume.EnsureSuccessStatusCode();
        var second = (await resume.Content.ReadFromJsonAsync<Preparation>())!;
        using var activated = await ActivateAsync(second, 1);
        activated.EnsureSuccessStatusCode();
        var continued = sample with { StartedAt = Clock.Now.AddMinutes(1), PreparationId = second.PreparationId };
        using var more = await RecordAsync(Guid.NewGuid(), continued);
        using var repeat = await RecordAsync(Guid.NewGuid(), continued with { StartedAt = Clock.Now.AddMinutes(2) });

        more.EnsureSuccessStatusCode();
        repeat.EnsureSuccessStatusCode();
        var rows = await ReadSignalsAsync(session);
        rows.Should().HaveCount(3).And.OnlyContain(row => row.EntryId == first.PreparationId && !row.Explicit);
        rows.Should().ContainSingle(row => row.Category == WaveCategories.New);
        rows.Count(row => row.Category is null).Should().Be(2);
    }

    [TestCase(true, WaveCategories.Favorite)]
    [TestCase(false, WaveCategories.New)]
    public async Task RecordPlayback_FreezesAccountLikesAtFirstSound_WhenLikeChangesBeforeAndAfterStart(
        bool likedAtStart, string expected)
    {
        var session = await RegisterAsync();
        var path = $"/collection/likes/{VideoId}";
        if (!likedAtStart)
        {
            using var initial = await Client.PutAsync(path, null);
            initial.EnsureSuccessStatusCode();
        }
        var queue = await StartAutomaticAsync();
        queue.Current!.Category.Should().NotBe(expected);
        using var before = likedAtStart ? await Client.PutAsync(path, null) : await Client.DeleteAsync(path);
        before.EnsureSuccessStatusCode();
        var id = Guid.NewGuid();
        var sample = FirstSample with
        {
            PreparationId = queue.CurrentPreparationId,
            LikedTrackIds = likedAtStart ? [] : [VideoId]
        };

        using var first = await RecordAsync(id, sample);
        first.EnsureSuccessStatusCode();
        using var after = likedAtStart ? await Client.DeleteAsync(path) : await Client.PutAsync(path, null);
        after.EnsureSuccessStatusCode();
        using var progress = await RecordAsync(id, sample with { Sample = 1, ListenedMs = 20000 });

        progress.EnsureSuccessStatusCode();
        (await ReadSignalsAsync(session)).Should().ContainSingle().Which.Category.Should().Be(expected);
    }

    [TestCase(true, WaveCategories.Favorite)]
    [TestCase(false, WaveCategories.Familiar)]
    public async Task RecordPlayback_ChecksOtherPublications_WhenAnotherDeviceReactsBeforeFirstSound(
        bool liked, string expected)
    {
        var session = await RegisterAsync();
        Resolver.Titles[VideoId] = "Название из аудиопотока";
        var queue = await StartAutomaticAsync();
        queue.Current!.Category.Should().Be(WaveCategories.New);
        await using var host = CreateApplication();
        using var phone = CreateClientWithSameSession(host);
        using var scope = host.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var copy = new CollectionTrack
        {
            UserId = session.Profile.UserId, TrackId = "ym:111", Kind = TrackKinds.Music,
            Title = "Artist - Song (Official Audio)", Artist = "Artist", DurationMs = 182000
        };
        if (liked)
            database.CollectionTracks.Add(copy);
        var prior = new Listening
        {
            UserId = copy.UserId, PlayId = Guid.NewGuid(), TrackId = copy.TrackId, SourceId = "ym_111",
            Title = copy.Title, Artist = copy.Artist, DurationMs = copy.DurationMs, Kind = copy.Kind,
            StartedAt = Clock.Now.AddMinutes(-3)
        };
        prior.TryUpdate(0, 100000, 100000);
        database.Listenings.Add(prior);
        await database.SaveChangesAsync();

        var id = Guid.NewGuid();
        var sample = FirstSample with { PreparationId = queue.CurrentPreparationId };
        using var first = await phone.PutAsJsonAsync($"/history/{id}", sample);

        first.EnsureSuccessStatusCode();
        (await ReadSignalsAsync(session)).Single(row => row.PlayId == id).Category.Should().Be(expected);
    }

    [Test]
    public async Task RecordGuestPlayback_RejectsAccountCredentials_WithoutWritingHistory()
    {
        await RegisterAsync();
        await PrepareAndActivateAsync();

        using var response = await Client.PutAsJsonAsync($"/queue/plays/{Guid.NewGuid()}", FirstSample);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
        (await GetHistoryAsync()).Items.Should().BeEmpty();
    }

    [Test]
    public async Task GetHistory_PagesRepeatedTracks_WhenStartTimesMatchAndNewRowsArrive()
    {
        await RegisterAsync();
        await PrepareAndActivateAsync();
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        using var first = await RecordAsync(ids[0], FirstSample);
        using var second = await RecordAsync(ids[1], FirstSample);
        first.EnsureSuccessStatusCode();
        second.EnsureSuccessStatusCode();

        var page = await GetHistoryAsync("?limit=1");
        page.NextCursor.Should().NotBeNullOrEmpty();
        using var latest = await RecordAsync(Guid.NewGuid(), FirstSample with { StartedAt = Clock.Now.AddSeconds(5) });
        latest.EnsureSuccessStatusCode();
        var rest = await GetHistoryAsync($"?limit=1&cursor={page.NextCursor}");

        page.Items.Concat(rest.Items).Select(item => item.PlayId).Should().BeEquivalentTo(ids);
        rest.NextCursor.Should().BeNull();
        (await GetHistoryAsync()).Items.First().StartedAt.Should().BeAfter(Clock.Now);
    }

    [Test]
    public async Task RecordPlayback_RejectsBadData_BeforeSaving()
    {
        await RegisterAsync();
        await PrepareAndActivateAsync();

        using var negative = await RecordAsync(Guid.NewGuid(), FirstSample with { ListenedMs = -1 });
        using var negativeSample = await RecordAsync(Guid.NewGuid(), FirstSample with { Sample = -1 });
        using var source = await RecordAsync(Guid.NewGuid(), FirstSample with { SourceId = "other" });
        using var incomplete = await Client.PutAsJsonAsync($"/history/{Guid.NewGuid()}", new { trackId = VideoId });

        await AssertProblemAsync(negative, HttpStatusCode.BadRequest, "invalid");
        await AssertProblemAsync(negativeSample, HttpStatusCode.BadRequest, "invalid");
        await AssertProblemAsync(source, HttpStatusCode.UnprocessableEntity, "invalid_source");
        await AssertProblemAsync(incomplete, HttpStatusCode.BadRequest, "invalid");
        (await GetHistoryAsync()).Items.Should().BeEmpty();
    }

    [TestCase("?limit=0")]
    [TestCase("?limit=101")]
    [TestCase("?cursor=")]
    [TestCase("?cursor=broken")]
    public async Task GetHistory_RejectsInvalidPagination_ForSignedInListener(string query)
    {
        await RegisterAsync();

        using var response = await Client.GetAsync("/history" + query);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
    }

    private Task<HttpResponseMessage> RecordAsync(Guid id, PlaySample sample) =>
        Client.PutAsJsonAsync($"/history/{id}", sample);

    private async Task<PlaybackQueue> StartAutomaticAsync()
    {
        Search.Results = [new(VideoId, "Song", "Artist", TimeSpan.FromMinutes(3), TrackKinds.Music)];
        var request = new PrepareRequest(new Target("wave", MoodId: "focus"));
        using var prepared = await Client.PostAsJsonAsync("/preparations", request);
        prepared.EnsureSuccessStatusCode();
        var ready = (await prepared.Content.ReadFromJsonAsync<Preparation>())!;
        using var activated = await ActivateAsync(ready, 0);
        activated.EnsureSuccessStatusCode();

        return (await activated.Content.ReadFromJsonAsync<PlaybackQueue>())!;
    }

    private async Task<Listening[]> ReadSignalsAsync(Session session)
    {
        await using var host = CreateApplication();
        using var scope = host.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        return await database.Listenings.Where(row => row.UserId == session.Profile.UserId).ToArrayAsync();
    }

    private async Task<HistoryPage> GetHistoryAsync(string query = "") =>
        (await Client.GetFromJsonAsync<HistoryPage>("/history" + query))!;
}
