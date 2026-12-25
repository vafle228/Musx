using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Musx.Api.IntegrationTests.Fakes;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Api.Settings;
using Musx.Core.Catalog;
using Musx.Infrastructure.Providers.Yandex.Interfaces;
using Musx.Infrastructure.Providers.Yandex.Models;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class YandexConnectionTests : AccountFixture
{
    private const string Path = "/connections/yandex";
    private const string TrackId = "ym:42";
    private const string SourceId = "ym_42";
    private FakeYandexAuthorization login = null!;

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.Configure<MemoryCacheOptions>(options => options.Clock = Clock);
        login = new FakeYandexAuthorization();
        services.AddSingleton<IYandexAuthorization>(login);
        services.Configure<YandexSettings>(options => options.Enabled = true);
    }

    [Test]
    public async Task Connect_HidesDeviceSecretAndEnforcesPollingInterval()
    {
        await RegisterAsync();

        using var response = await Client.PostAsync(Path, null);
        var code = (await response.Content.ReadFromJsonAsync<DeviceLogin>())!;
        using var early = await ConfirmAsync(code);

        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        (await response.Content.ReadAsStringAsync()).Should().NotContain("device-secret");
        (await early.Content.ReadFromJsonAsync<YandexConnection>())!.Connected.Should().BeFalse();
        login.Polls.Should().Be(0);
    }

    [Test]
    public async Task Confirm_RejectsOtherSession_EvenForSameListener()
    {
        var account = await RegisterAsync();
        var code = await StartAsync();
        using var signIn = await Client.PostAsJsonAsync("/session", new { account.Profile.Email, password = Password });
        Authenticate((await signIn.Content.ReadFromJsonAsync<Session>())!.AccessToken);

        using var response = await ConfirmAsync(code);

        await AssertProblemAsync(response, HttpStatusCode.Gone, "expired");
        login.Polls.Should().Be(0);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Confirm_CannotReconnect_AfterConcurrentDisconnect(bool cancelAttempt)
    {
        await RegisterAsync();
        var code = await StartAsync();
        login.Pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        login.Resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var confirmation = ConfirmAsync(code);
        await login.Pending.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var path = cancelAttempt ? $"{Path}?connectionId={code.ConnectionId}" : Path;
        using var disconnect = await Client.DeleteAsync(path);
        login.Resume.SetResult();
        using var response = await confirmation;

        await AssertProblemAsync(response, HttpStatusCode.Gone, "expired");
        (await Client.GetFromJsonAsync<YandexConnection>(Path))!.Connected.Should().BeFalse();
    }

    [Test]
    public async Task Cancel_RevokesConfirmedAttempt_WithoutDisconnectingNextLogin()
    {
        await RegisterAsync();
        var code = await StartAsync();
        using var confirmed = await ConfirmAsync(code);
        confirmed.EnsureSuccessStatusCode();
        var path = $"{Path}?connectionId={code.ConnectionId}";

        using var cancel = await Client.DeleteAsync(path);
        var disconnected = await Client.GetFromJsonAsync<YandexConnection>(Path);
        using var reconnect = await ConfirmAsync(await StartAsync());
        using var retry = await Client.DeleteAsync(path);

        cancel.StatusCode.Should().Be(HttpStatusCode.NoContent);
        disconnected!.Connected.Should().BeFalse();
        retry.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await Client.GetFromJsonAsync<YandexConnection>(Path))!.Connected.Should().BeTrue();
    }

    [TestCase("")]
    [TestCase("not-a-guid")]
    public async Task Cancel_RejectsMalformedId_WithoutDisconnectingCurrentSession(string id)
    {
        await ConnectAsync();

        using var response = await Client.DeleteAsync($"{Path}?connectionId={id}");

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
        (await Client.GetFromJsonAsync<YandexConnection>(Path))!.Connected.Should().BeTrue();
    }

    [Test]
    public async Task Search_RequiresNewConnection_WhenYandexRevokesAccess()
    {
        await ConnectAsync();
        login.Music.Unauthorized = true;

        using var response = await Client.PostAsJsonAsync("/search", new { query = "mix", provider = "yandex" });

        await AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity, "invalid_source");
        (await Client.GetFromJsonAsync<YandexConnection>(Path))!.Connected.Should().BeFalse();
        using var reconnect = await ConfirmAsync(await StartAsync());
        (await reconnect.Content.ReadFromJsonAsync<YandexConnection>())!.Connected.Should().BeTrue();
    }

    [Test]
    public async Task Queue_DropsExpiredEntries_EvenAfterReconnectingBeforeNextWrite()
    {
        await ConnectAsync();
        await PrepareAndActivateAsync();
        var request = new EnqueueRequest(TrackId, "next");
        using var queued = await Client.PostAsJsonAsync("/queue/entries?revision=1", request);
        queued.EnsureSuccessStatusCode();

        Clock.Now += TimeSpan.FromHours(1);
        var expired = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        using var reconnect = await ConfirmAsync(await StartAsync());
        var current = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        using var stale = await Client.PostAsJsonAsync("/queue/entries?revision=2", request);
        using var updated = await Client.PostAsJsonAsync("/queue/entries?revision=3", request);

        expired!.Revision.Should().Be(3);
        expired.Upcoming.Should().NotContain(entry => entry.Track.TrackId == TrackId);
        current.Should().BeEquivalentTo(expired);
        await AssertProblemAsync(stale, HttpStatusCode.Conflict, "queue_changed");
        (await updated.Content.ReadFromJsonAsync<PlaybackQueue>())!.Revision.Should().Be(4);
    }

    [Test]
    public async Task GetQueue_DoesNotRestoreExpiredEntries_AfterRestart()
    {
        await ConnectAsync();
        var track = await PrepareAsync(new PrepareRequest(new Target("track", TrackId), SourceId));
        using var activation = await ActivateAsync(track, 0);
        activation.EnsureSuccessStatusCode();
        Clock.Now += TimeSpan.FromHours(1);

        var expired = (await Client.GetFromJsonAsync<PlaybackQueue>("/queue"))!;
        await using var host = CreateApplication();
        using var phone = CreateClientWithSameSession(host);
        var restored = await phone.GetFromJsonAsync<PlaybackQueue>("/queue");

        expired.Current.Should().BeNull();
        expired.CurrentPreparationId.Should().BeNull();
        expired.Revision.Should().Be(2);
        restored.Should().BeEquivalentTo(expired);
    }

    [Test]
    public async Task GetQueue_KeepsYandexPositionWithoutRestoringAccess_UntilReconnected()
    {
        await ConnectAsync();
        var track = await PrepareAsync(new PrepareRequest(new Target("track", TrackId), SourceId));
        using var activation = await ActivateAsync(track, 0);
        activation.EnsureSuccessStatusCode();
        var sample = new PlaySample(0, TrackId, SourceId, Clock.Now, 17_500, 1000, track.PreparationId);
        using var saved = await Client.PutAsJsonAsync($"/history/{Guid.NewGuid()}", sample);
        saved.EnsureSuccessStatusCode();
        await using var host = CreateApplication();
        using var phone = CreateClientWithSameSession(host);

        var resume = new PrepareRequest(new Target("current"));
        using var denied = await phone.PostAsJsonAsync("/preparations", resume);
        using var edit = await phone.PostAsJsonAsync("/queue/entries?revision=1", new EnqueueRequest(VideoId, "next"));
        edit.EnsureSuccessStatusCode();
        var queue = (await edit.Content.ReadFromJsonAsync<PlaybackQueue>())!;
        using var challenge = await phone.PostAsync(Path, null);
        var code = (await challenge.Content.ReadFromJsonAsync<DeviceLogin>())!;
        Clock.Now += TimeSpan.FromSeconds(6);
        using var confirm = await phone.PostAsJsonAsync(Path + "/confirm", new ConfirmConnection(code.ConnectionId));
        confirm.EnsureSuccessStatusCode();
        using var prepare = await phone.PostAsJsonAsync("/preparations", resume);
        var ready = (await prepare.Content.ReadFromJsonAsync<Preparation>())!;
        using var resumed = await phone.PutAsJsonAsync("/queue/current?revision=2", new Activation(ready.PreparationId));

        await AssertProblemAsync(denied, HttpStatusCode.UnprocessableEntity, "invalid_source");
        queue.Current!.Track.TrackId.Should().Be(TrackId);
        queue.Upcoming[0].Track.TrackId.Should().Be(VideoId);
        queue.PositionMs.Should().Be(17_500);
        resumed.EnsureSuccessStatusCode();
        (await resumed.Content.ReadFromJsonAsync<PlaybackQueue>())!.PositionMs.Should().Be(17_500);
    }

    [Test]
    public async Task ChangeMode_ExcludesDisconnectedYandexFromReserve_ButKeepsCurrentAndManualEntriesAfterRestart()
    {
        await ConnectAsync();
        login.Music.UseFocusPlaylist();
        Search.Results = [];
        var wave = await StartMoodAsync();
        wave.Current!.Track.TrackId.Should().StartWith("ym:");
        wave.Upcoming.Should().HaveCount(5).And.OnlyContain(entry => entry.Track.TrackId.StartsWith("ym:"));
        using var enqueue = await Client.PostAsJsonAsync($"/queue/entries?revision={wave.Revision}",
            new EnqueueRequest(TrackId, "next"));
        enqueue.EnsureSuccessStatusCode();
        var queued = (await enqueue.Content.ReadFromJsonAsync<PlaybackQueue>())!;
        await using var host = CreateApplication();
        using var phone = CreateClientWithSameSession(host);
        const string FreshId = "newtrack001";
        Search.Results = [new(FreshId, "New", "Other", TimeSpan.FromMinutes(3), "music")];

        using var changed = await phone.PatchAsJsonAsync($"/settings?revision={queued.Revision}",
            new SettingsPatch(new RecommendationSettings("discovery")));
        changed.EnsureSuccessStatusCode();
        var refreshed = (await changed.Content.ReadFromJsonAsync<WaveSettings>())!.Queue;

        refreshed.Current.Should().BeEquivalentTo(queued.Current);
        refreshed.Upcoming[0].Should().BeEquivalentTo(queued.Upcoming[0]);
        refreshed.Upcoming.Should().Contain(entry => entry.Track.TrackId == FreshId);
        refreshed.Upcoming.Where(entry => entry.Origin == "wave")
            .Should().OnlyContain(entry => !entry.Track.TrackId.StartsWith("ym:"));
    }

    [Test]
    public async Task Search_GroupsOnlyMatchingRecordings_AndPreservesTheSelectedSource()
    {
        await ConnectAsync();
        Search.Results = [new(VideoId, "Mira - Sun (Official Audio)", "Mira - Topic", TimeSpan.FromMinutes(3), "music")];
        login.Music.SearchResults =
        [
            new("42", "Sun", "Mira", TimeSpan.FromSeconds(181), "https://avatars.yandex.net/cover"),
            new("57", "Sun (Live)", "Mira", TimeSpan.FromSeconds(181), null)
        ];

        using var response = await Client.PostAsJsonAsync("/search", new { query = "Mira Sun", limit = 2 });
        var page = (await response.Content.ReadFromJsonAsync<SearchPage>())!;
        var alternative = page.Alternatives![VideoId];
        var prepared = await PrepareAsync(new PrepareRequest(new Target("track", alternative.TrackId), alternative.DefaultSourceId));

        page.Items.Select(track => track.TrackId).Should().Equal(VideoId, "ym:57");
        page.Alternatives.Should().ContainSingle();
        alternative.TrackId.Should().Be(TrackId);
        alternative.CoverUrl.Should().Be("https://avatars.yandex.net/cover");
        prepared.SourceId.Should().Be(SourceId);
        prepared.Track.TrackId.Should().Be(TrackId);
    }

    [Test]
    public async Task Search_ShowsEveryPublication_WhenTheMatchIsAmbiguous()
    {
        await ConnectAsync();
        Search.Results = [new(VideoId, "Sun", "Mira", TimeSpan.FromMinutes(3), "music")];
        login.Music.SearchResults =
        [
            new("42", "Sun", "Mira", TimeSpan.FromSeconds(179), null),
            new("57", "Sun", "Mira", TimeSpan.FromSeconds(181), null)
        ];

        using var response = await Client.PostAsJsonAsync("/search", new { query = "Mira Sun" });
        var page = (await response.Content.ReadFromJsonAsync<SearchPage>())!;

        page.Items.Select(track => track.TrackId).Should().Equal(VideoId, TrackId, "ym:57");
        page.Alternatives.Should().BeNull();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task StartWave_SelectsPreferredAvailablePublication_WhenTheCatalogConfirmsAPair(bool previewOnly)
    {
        await ConnectAsync();
        Search.Results = [new(VideoId, "Film", "Artist", TimeSpan.FromSeconds(286), "music")];
        login.Music.SearchResults = [new("42", "Audio", "Artist", TimeSpan.FromSeconds(258), null)];
        login.Music.Preview = previewOnly;
        Catalog.Snapshot = CatalogSnapshot.Create([(VideoId, TrackId, true)]);
        Catalog.Publications = [new(TrackId, "Audio", "Artist", SourceId, [new Source(SourceId, 258_000, "yandex")], "music")];
        var request = new PrepareRequest(new Target("wave", MoodId: "focus"), PreferredProvider: "yandex");

        var prepared = await PrepareAsync(request);
        using var response = await ActivateAsync(prepared, 0);
        response.EnsureSuccessStatusCode();
        var queue = (await response.Content.ReadFromJsonAsync<PlaybackQueue>())!;

        var expected = previewOnly ? VideoId : TrackId;
        prepared.Track.TrackId.Should().Be(expected);
        queue.Current!.Track.TrackId.Should().Be(expected);
        queue.Current.SourceId.Should().Be(previewOnly ? "yt_" + VideoId : SourceId);
        queue.Upcoming.Should().NotContain(item => item.Track.TrackId == TrackId || item.Track.TrackId == VideoId);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Wave_DropsMatchingPublicationFromUpcoming_ButKeepsTheLiveVersion(bool skipped)
    {
        await ConnectAsync();
        Search.Results = [new(VideoId, "Sun", "Mira - Topic", TimeSpan.FromMinutes(3), "music")];
        login.Music.SearchResults =
        [
            new("42", "Sun", "Mira", TimeSpan.FromMinutes(3), null),
            new("57", "Sun (Live)", "Mira", TimeSpan.FromMinutes(3), null)
        ];

        var queue = await StartMoodAsync();
        var offered = queue.Upcoming.Select(item => item.Track.TrackId).ToList();
        for (var i = 0; i < 5; i++)
        {
            queue = await AdvanceAsync(queue, 1, true, skipped);
            offered.AddRange(queue.Upcoming.Select(item => item.Track.TrackId));
        }

        offered.Should().NotContain(TrackId).And.Contain("ym:57");
    }

    [Test]
    public async Task Enqueue_ReplacesAutomaticCopyButKeepsManualOnes_WhenSourcesMatch()
    {
        await ConnectAsync();
        Search.Results = [new(VideoId, "Moon", "Other", TimeSpan.FromMinutes(3), "music")];
        login.Music.SearchResults = [new("42", "Sun", "Mira", TimeSpan.FromMinutes(3), null)];
        var queue = await StartMoodAsync();
        queue.Upcoming.Should().Contain(entry => entry.Track.TrackId == TrackId);
        const string CopyId = "ytmatching1";
        Search.Results = [new(CopyId, "Sun", "Mira - Topic", TimeSpan.FromMinutes(3), "music")];
        using var found = await Client.PostAsJsonAsync("/search", new { query = "Mira Sun" });
        found.EnsureSuccessStatusCode();

        using var first = await Client.PostAsJsonAsync($"/queue/entries?revision={queue.Revision}",
            new EnqueueRequest(CopyId, "next"));
        first.EnsureSuccessStatusCode();
        using var second = await Client.PostAsJsonAsync($"/queue/entries?revision={queue.Revision + 1}",
            new EnqueueRequest(TrackId, "last"));
        second.EnsureSuccessStatusCode();
        var result = (await second.Content.ReadFromJsonAsync<PlaybackQueue>())!;

        result.Upcoming[0].Track.TrackId.Should().Be(CopyId);
        result.Upcoming[^1].Track.TrackId.Should().Be(TrackId);
        result.Upcoming.Where(entry => entry.Origin == "wave").Should().NotContain(entry => entry.Track.TrackId == TrackId);
    }

    [Test]
    public async Task Search_InterleavesSources_AndAppliesOneTotalLimit()
    {
        await ConnectAsync();
        Search.Results = [
            new(VideoId, "Song", "Artist", TimeSpan.FromMinutes(3), "music"),
            new("jPQ2TD7DK1w", "Track", "Singer", TimeSpan.FromMinutes(4), "music")
        ];

        using var response = await Client.PostAsJsonAsync("/search", new { query = "mix", limit = 3 });

        var page = (await response.Content.ReadFromJsonAsync<SearchPage>())!;
        page.YandexConnected.Should().BeTrue();
        page.Items.Select(t => t.TrackId).Should().Equal(VideoId, TrackId, "jPQ2TD7DK1w");
        page.Items[1].Sources.Single().Provider.Should().Be("yandex");
        page.Items[1].CoverUrl.Should().Be("https://avatars.yandex.net/cover");
    }

    [TestCase("https://music.yandex.ru/album/123/track/42?utm_source=test")]
    [TestCase("music.yandex.by/track/42/")]
    public async Task Search_ResolvesOnlyYandex_ForTrackLink(string query)
    {
        await ConnectAsync();

        using var response = await Client.PostAsJsonAsync("/search", new { query });

        (await response.Content.ReadFromJsonAsync<SearchPage>())!.Items.Single().DefaultSourceId.Should().Be(SourceId);
        Search.RequestCount.Should().Be(0);
        Resolver.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task Search_ReturnsSecondSource_WhenYouTubeFails()
    {
        await ConnectAsync();
        Search.Failure = new YouTubeException(YouTubeErrorCode.ProviderUnavailable);

        using var response = await Client.PostAsJsonAsync("/search", new { query = "mix" });

        var page = (await response.Content.ReadFromJsonAsync<SearchPage>())!;
        page.Items.Select(t => t.TrackId).Should().Equal(TrackId, "ym:57");
        page.Partial.Should().BeTrue();
    }

    [Test]
    public async Task Search_PreservesRowOrder_WhenPreferredProviderChanges()
    {
        await ConnectAsync();
        Catalog.Hits = [];
        Catalog.Snapshot = CatalogSnapshot.Create([(VideoId, TrackId, true)]);
        Search.Results =
        [
            new(VideoId, "Sun", "Mira", TimeSpan.FromSeconds(208), "music"),
            new("anotherid01", "Moon", "Mira", TimeSpan.FromSeconds(196), "music")
        ];
        login.Music.SearchResults = [new("42", "Sun", "Mira", TimeSpan.FromMinutes(3), null)];

        using var first = await Client.PostAsJsonAsync("/search", new { query = "Mira", preferredProvider = "youtube" });
        using var second = await Client.PostAsJsonAsync("/search", new { query = "Mira", preferredProvider = "yandex" });
        var youtube = (await first.Content.ReadFromJsonAsync<SearchPage>())!;
        var yandex = (await second.Content.ReadFromJsonAsync<SearchPage>())!;

        youtube.Items.Select(track => track.TrackId).Should().Equal(VideoId, "anotherid01");
        yandex.Items.Select(track => track.TrackId).Should().Equal(TrackId, "anotherid01");
        yandex.Confirmed.Should().Equal(TrackId);
        yandex.Variants![TrackId].Should().ContainSingle().Which.TrackId.Should().Be(VideoId);
        Catalog.Observed.Should().Contain(track => track.TrackId == TrackId);
    }

    [Test]
    public async Task Search_ShowsCatalogResultsWithWarning_WhenBothProvidersFail()
    {
        await ConnectAsync();
        Catalog.Hits = [new(new Track(TrackId, "Sun", "Mira", SourceId, [new Source(SourceId, 180_000, "yandex")]), true)];
        Search.Failure = new YouTubeException(YouTubeErrorCode.ProviderUnavailable);
        login.Music.Offline = true;

        using var response = await Client.PostAsJsonAsync("/search", new { query = "Sun" });
        var page = (await response.Content.ReadFromJsonAsync<SearchPage>())!;

        page.Items.Should().ContainSingle().Which.TrackId.Should().Be(TrackId);
        page.Partial.Should().BeTrue();
        page.YandexConnected.Should().BeTrue();
    }

    [Test]
    public async Task Search_DoesNotReplaceExplicitSelection_WhenYandexFails()
    {
        await ConnectAsync();
        login.Music.Offline = true;

        using var response = await Client.PostAsJsonAsync("/search", new { query = "mix", provider = "yandex" });

        var error = await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "provider_unavailable");
        error.GetRawText().Should().NotContain("secret");
        Search.RequestCount.Should().Be(0);
    }

    [TestCase("track")]
    [TestCase("download")]
    public async Task Prepare_DeniesOtherAccountAndGuest_WhenIdIsKnown(string target)
    {
        var first = await ConnectAsync();
        using var found = await Client.PostAsJsonAsync("/search", new { query = "mix", provider = "yandex" });
        var request = new PrepareRequest(new Target(target, TrackId), SourceId);

        await RegisterAsync();
        using var other = await Client.PostAsJsonAsync("/preparations", request);
        Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", first.Profile.UserId.ToString("N"));
        using var guest = await Client.PostAsJsonAsync("/preparations", request);

        await AssertProblemAsync(other, HttpStatusCode.UnprocessableEntity, "invalid_source");
        await AssertProblemAsync(guest, HttpStatusCode.UnprocessableEntity, "invalid_source");
        Resolver.RequestCount.Should().Be(0);
    }

    [TestCase("track")]
    [TestCase("download")]
    public async Task Prepare_KeepsYouTubePlaying_WhenOnlyPreviewIsAvailable(string target)
    {
        await ConnectAsync();
        var playing = await PrepareAndActivateAsync();
        login.Music.Preview = true;

        using var response = await Client.PostAsJsonAsync("/preparations", new PrepareRequest(new Target(target, TrackId), SourceId));

        await AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity, "track_unavailable");
        (await Client.GetFromJsonAsync<PlaybackQueue>("/queue"))!.Current!.EntryId.Should().Be(playing.PreparationId);
    }

    [Test]
    public async Task Wave_MixesPlatforms_WithoutSendingYandexIdToYouTube()
    {
        await ConnectAsync();
        Search.Results = [new(VideoId, "Song", "Artist", TimeSpan.FromMinutes(3), "music")];
        using var found = await Client.PostAsJsonAsync("/search", new { query = "mix", provider = "yandex" });

        var prepared = await PrepareAsync(new PrepareRequest(new Target("wave", TrackId), SourceId));
        using var activation = await ActivateAsync(prepared, 0);

        var queue = (await activation.Content.ReadFromJsonAsync<PlaybackQueue>())!;
        queue.Current!.SourceId.Should().Be(SourceId);
        queue.Upcoming.Select(entry => entry.SourceId).Should().Contain(["yt_" + VideoId, "ym_57"]);
        Search.Query.Should().Be("Исполнитель 42");
        login.Music.SeedId.Should().Be("42");
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Advance_KeepsScrolledTracksOutOfLaterRefills_WhenYandexRepeatsTheSamePage(bool preload)
    {
        await ConnectAsync();
        login.Music.UseFocusPlaylist();
        var queue = await StartMoodAsync();
        var offered = queue.Upcoming.Prepend(queue.Current!).Select(item => item.Track.TrackId).ToList();

        foreach (var steps in new[] { 3, 1, 3, 1, 2, 1, 1, 1, 1, 1 })
        {
            var previous = queue.Upcoming;
            queue = await AdvanceAsync(queue, steps, preload);
            queue.Current!.Track.TrackId.Should().Be(previous[steps - 1].Track.TrackId);
            queue.Upcoming.Should().HaveCount(5);
            offered.AddRange(queue.Upcoming.Skip(previous.Length - steps).Select(item => item.Track.TrackId));
        }

        login.Music.SearchCount.Should().BeGreaterThan(1);
        offered.Should().OnlyHaveUniqueItems();
    }

    [Test]
    public async Task Advance_StopsBeforeReplayingEarlySkips_WhenYandexAndReserveAreExhausted()
    {
        await ConnectAsync();
        var queue = await StartMoodAsync();
        var played = new List<string> { queue.Current!.Track.TrackId };

        while (queue.Upcoming.Length > 0 && played.Count < 15)
        {
            queue = await AdvanceAsync(queue, 1, false);
            played.Add(queue.Current!.Track.TrackId);
        }

        login.Music.SearchCount.Should().BeGreaterThan(1);
        played.Should().Contain(["ym:42", "ym:57"]).And.OnlyHaveUniqueItems();
        queue.Upcoming.Should().BeEmpty();
    }

    [Test]
    public async Task Activate_CrossesProviders_WithPreloadAndManualSource()
    {
        await ConnectAsync();
        await PrepareAndActivateAsync();
        var enqueue = new EnqueueRequest(TrackId, "next", SourceId);
        using var added = await Client.PostAsJsonAsync("/queue/entries?revision=1", enqueue);
        var queue = (await added.Content.ReadFromJsonAsync<PlaybackQueue>())!;
        var target = new Target("entry", EntryId: queue.Upcoming[0].EntryId);

        var prepared = await PrepareAsync(new PrepareRequest(target, Preload: true));
        using var prefix = await Client.PostAsync($"/preparations/{prepared.PreparationId}/prefix", null);
        using var activation = await ActivateAsync(prepared, 2);
        var next = (await activation.Content.ReadFromJsonAsync<PlaybackQueue>())!;
        var back = await PrepareAsync(new PrepareRequest(new Target("previous")));
        using var previous = await ActivateAsync(back, 3);

        prefix.StatusCode.Should().Be(HttpStatusCode.NoContent);
        next.Current!.SelectionMode.Should().Be("manual");
        next.Current.SourceId.Should().Be(SourceId);
        next.Previous!.SourceId.Should().Be("yt_" + VideoId);
        (await previous.Content.ReadFromJsonAsync<PlaybackQueue>())!.Current!.SourceId.Should().Be("yt_" + VideoId);
    }

    [TestCase("track")]
    [TestCase("download")]
    public async Task Media_UsesMp3RangeWithoutMp4Index_AndRevokesTicketOnDisconnect(string target)
    {
        await ConnectAsync();
        var track = await PrepareAsync(new PrepareRequest(new Target(target, TrackId), SourceId));
        using var get = new HttpRequestMessage(HttpMethod.Get, track.Media.Url);
        get.Headers.Range = new RangeHeaderValue(10, 19);

        using var bytes = await Client.SendAsync(get);
        using var head = await Client.SendAsync(new HttpRequestMessage(HttpMethod.Head, track.Media.Url));
        using var disconnect = await Client.DeleteAsync(Path);
        using var denied = await Client.GetAsync(track.Media.Url);

        track.Media.ContentType.Should().Be("audio/mpeg");
        track.Media.Url.Should().NotContain("secret");
        bytes.StatusCode.Should().Be(HttpStatusCode.PartialContent);
        bytes.Content.Headers.ContentType!.MediaType.Should().Be("audio/mpeg");
        bytes.Content.Headers.ContentLength.Should().Be(10);
        head.Content.Headers.ContentLength.Should().Be(FakeCdnHandler.SongSize);
        head.Content.Headers.ContentType!.MediaType.Should().Be("audio/mpeg");
        Cdn.ReceivedAuthorization.Should().BeFalse();
        Cdn.RequestCount.Should().Be(1);
        await AssertProblemAsync(denied, HttpStatusCode.Unauthorized, "invalid_ticket");
    }

    [Test]
    public async Task Download_RecordsLocalPlaybackAfterDisconnect_WithoutRequestingAnotherTicket()
    {
        await ConnectAsync();
        var prepared = await PrepareAsync(new PrepareRequest(new Target("download", TrackId), SourceId));
        var audio = await Client.GetByteArrayAsync(prepared.Media.Url);
        using var disconnected = await Client.DeleteAsync(Path);
        disconnected.EnsureSuccessStatusCode();
        var queue = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        var sample = new PlaySample(0, TrackId, SourceId, Clock.Now, 1000, 1000, Offline: true);

        using var recorded = await Client.PutAsJsonAsync($"/history/{Guid.NewGuid()}", sample);

        audio.LongLength.Should().Be(prepared.Media.SizeBytes);
        recorded.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var history = await Client.GetFromJsonAsync<HistoryPage>("/history");
        history!.Items.Single().Track.Should().BeEquivalentTo(prepared.Track);
        (await Client.GetFromJsonAsync<PlaybackQueue>("/queue")).Should().BeEquivalentTo(queue);
        Resolver.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task Collection_RetainsSourceInLikesAndHistory_AfterNewSession()
    {
        var account = await ConnectAsync();
        var track = await PrepareAsync(new PrepareRequest(new Target("track", TrackId), SourceId));
        using var active = await ActivateAsync(track, 0);
        var sample = new PlaySample(0, TrackId, SourceId, Clock.Now, 1000, 1000);

        using var recorded = await Client.PutAsJsonAsync($"/history/{Guid.NewGuid()}", sample);
        using var liked = await Client.PutAsync("/collection/likes/ym%3A42", null);
        using var login = await Client.PostAsJsonAsync("/session", new { account.Profile.Email, password = Password });
        Authenticate((await login.Content.ReadFromJsonAsync<Session>())!.AccessToken);

        recorded.StatusCode.Should().Be(HttpStatusCode.NoContent);
        liked.StatusCode.Should().Be(HttpStatusCode.OK);
        var library = await Client.GetFromJsonAsync<CollectionSnapshot>("/collection");
        var history = await Client.GetFromJsonAsync<HistoryPage>("/history");
        library!.Likes.Single().DefaultSourceId.Should().Be(SourceId);
        library.Likes.Single().CoverUrl.Should().Be(track.Track.CoverUrl);
        history!.Items.Single().Track.Sources.Single().Provider.Should().Be("yandex");
        history.Items.Single().Track.CoverUrl.Should().Be(track.Track.CoverUrl);
    }

    [Test]
    public async Task Disconnect_ChangesRevisionAndDropsYandexEntries_WithoutRemovingYouTube()
    {
        await ConnectAsync();
        await PrepareAndActivateAsync();
        using var queued = await Client.PostAsJsonAsync("/queue/entries?revision=1", new EnqueueRequest(TrackId, "next"));
        queued.EnsureSuccessStatusCode();

        using var disconnect = await Client.DeleteAsync(Path);
        var queue = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");

        disconnect.StatusCode.Should().Be(HttpStatusCode.NoContent);
        queue!.Revision.Should().Be(3);
        queue.Current!.Track.TrackId.Should().Be(VideoId);
        queue.Upcoming.Should().NotContain(item => item.Track.TrackId.StartsWith("ym:"));
    }

    [Test]
    public async Task Taste_KeepsExamplesRemovableAfterDisconnect_WithoutPlayingUnavailableTracks()
    {
        await ConnectAsync();
        const string Taste = "/taste";
        var example = new { revision = 0, action = "toggle", kind = "artist", trackId = TrackId };
        using var page = await Client.PostAsJsonAsync(Taste + "/search", new { query = "Исполнитель" });
        page.EnsureSuccessStatusCode();
        using var draft = await Client.PutAsJsonAsync(Taste, example);
        draft.EnsureSuccessStatusCode();
        using var confirmed = await Client.PutAsJsonAsync(Taste, new { revision = 1, action = "finish" });
        confirmed.EnsureSuccessStatusCode();

        using var disconnected = await Client.DeleteAsync(Path);
        disconnected.EnsureSuccessStatusCode();
        var wave = await PrepareAsync(new PrepareRequest(new Target("wave")));
        using var removed = await Client.PutAsJsonAsync(Taste, example with { revision = 2 });
        removed.EnsureSuccessStatusCode();
        var state = await removed.Content.ReadFromJsonAsync<TasteState>();

        wave.Track.TrackId.Should().NotStartWith("ym:");
        state!.Draft!.Examples.Should().BeEmpty();
        state.Confirmed!.Examples.Single().Track.TrackId.Should().Be(TrackId);
    }

    [Test]
    public async Task Search_DoesNotPassQueryToYandex_WhenExplicitlySelectingYouTube()
    {
        await ConnectAsync();

        using var response = await Client.PostAsJsonAsync("/search", new { query = "music", provider = "youtube" });

        response.EnsureSuccessStatusCode();
        Search.Query.Should().Be("music");
        login.Music.Query.Should().BeNull();
    }

    private async Task<PlaybackQueue> StartMoodAsync()
    {
        var prepared = await PrepareAsync(new PrepareRequest(new Target("wave", MoodId: "focus")));
        using var response = await ActivateAsync(prepared, 0);
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<PlaybackQueue>())!;
    }

    private async Task<PlaybackQueue> AdvanceAsync(PlaybackQueue queue, int steps, bool preload, bool skipped = true)
    {
        var target = new Target("entry", EntryId: queue.Upcoming[steps - 1].EntryId);
        var skip = skipped ? queue.Current!.EntryId : null;
        var prepared = await PrepareAsync(preload
            ? new PrepareRequest(target, Preload: true)
            : new PrepareRequest(target, SkippedEntryId: skip, AdvanceCount: steps));
        var activation = preload
            ? new Activation(prepared.PreparationId, skip, steps)
            : new Activation(prepared.PreparationId);
        using var response = await Client.PutAsJsonAsync($"/queue/current?revision={queue.Revision}", activation);
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<PlaybackQueue>())!;
    }

    private async Task<Session> ConnectAsync()
    {
        var session = await RegisterAsync();
        var code = await StartAsync();
        using var response = await ConfirmAsync(code);
        (await response.Content.ReadFromJsonAsync<YandexConnection>())!.Connected.Should().BeTrue();

        return session;
    }

    private async Task<DeviceLogin> StartAsync()
    {
        using var response = await Client.PostAsync(Path, null);
        response.EnsureSuccessStatusCode();
        Clock.Now += TimeSpan.FromSeconds(6);

        return (await response.Content.ReadFromJsonAsync<DeviceLogin>())!;
    }

    private Task<HttpResponseMessage> ConfirmAsync(DeviceLogin login) =>
        Client.PostAsJsonAsync(Path + "/confirm", new ConfirmConnection(login.ConnectionId));

    private async Task<Preparation> PrepareAsync(PrepareRequest request)
    {
        using var response = await Client.PostAsJsonAsync("/preparations", request);
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<Preparation>())!;
    }
}
