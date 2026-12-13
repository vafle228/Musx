using System.Net;
using System.Net.Http.Headers;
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
public sealed class TasteControllerTests : AccountFixture
{
    private const string Path = "/taste";
    private const string SearchPath = Path + "/search";
    private const string FavoriteId = "0QfZTKO-cpw";
    private const string OtherId = "jPQ2TD7DK1w";

    [Test]
    public async Task GetTaste_RejectsAPlayerSession_WhenTheListenerIsAGuest()
    {
        using var response = await Client.GetAsync(Path);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Test]
    public async Task GetTaste_HidesInvitationOnlyForThisAccount_AfterSkipping()
    {
        var session = await RegisterAsync();
        var before = await ReadAsync();

        await ChangeAsync(0, "skip");
        await RegisterAsync();
        var other = await ReadAsync();
        Authenticate(session.AccessToken);
        var saved = await ReadAsync();

        before.Should().BeEquivalentTo(new TasteState(0, "new", null, null));
        other.Should().BeEquivalentTo(before);
        saved.Should().BeEquivalentTo(new TasteState(1, "skipped", null, null));
    }

    [Test]
    public async Task Search_ReturnsNineDistinctExamples_WithoutResolvingAudio()
    {
        await RegisterAsync();

        var page = await SearchAsync("");

        page.Items.Should().HaveCount(9).And.OnlyHaveUniqueItems(item => item.TrackId);
        Search.RequestCount.Should().Be(0);
        Resolver.RequestCount.Should().Be(0);
        (await ReadAsync()).Revision.Should().Be(0);
    }

    [Test]
    public async Task Search_FiltersAmbiguousSongsAndCopies_WithoutResolvingLinks()
    {
        await RegisterAsync();
        Search.Results =
        [
            Song("exampleid01", "Star", "Mira"), Song("exampleid02", "Star (Audio)", "Mira - Topic"),
            Song("exampleid03", "Interview", "Mira") with { Kind = TrackKinds.Uncertain }
        ];

        var page = await SearchAsync("https://www.youtube.com/watch?v=exampleid01");
        var state = await ToggleAsync(0, "exampleid01", "artist");

        page.Items.Should().ContainSingle().Which.TrackId.Should().Be("exampleid01");
        var example = state.Draft!.Examples.Should().ContainSingle().Which;
        example.Kind.Should().Be("artist");
        example.Track.Artist.Should().Be("Mira");
        Resolver.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task Toggle_UsesTheDisplayedStarter_WhenPlaybackSearchClassifiesItAsUncertain()
    {
        await RegisterAsync();
        var page = await SearchAsync("");
        Search.Results = [Song(VideoId, "Other title", "Another channel") with { Kind = TrackKinds.Uncertain }];
        using var search = await Client.PostAsJsonAsync("/search", new { query = "music" });
        search.EnsureSuccessStatusCode();

        var state = await ToggleAsync(0, VideoId);

        var example = state.Draft!.Examples.Single();
        example.Track.Should().BeEquivalentTo(page.Items.Single(item => item.TrackId == VideoId));
    }

    [Test]
    public async Task Toggle_UsesTheListenersOwnSearch_WhenTwoAccountsSeeDifferentMetadata()
    {
        var first = await RegisterAsync();
        const string TrackId = "exampleid01";
        Search.Results = [Song(TrackId, "First", "Mira")];
        await SearchAsync("Mira");
        await RegisterAsync();
        Search.Results = [Song(TrackId, "Second", "Other")];
        await SearchAsync("Other");
        Authenticate(first.AccessToken);

        var state = await ToggleAsync(0, TrackId, "artist");

        state.Draft!.Examples.Single().Track.Artist.Should().Be("Mira");
    }

    [Test]
    public async Task Toggle_RequiresRemovingASelection_BeforeChoosingAThird()
    {
        await RegisterAsync();
        await ToggleAsync(0, VideoId, "artist");
        await ToggleAsync(1, OtherId);

        using var rejected = await Client.PutAsJsonAsync(Path, new
            { revision = 2, action = "toggle", trackId = FavoriteId, kind = "track" });
        await ToggleAsync(2, VideoId, "artist");
        var saved = await ToggleAsync(3, FavoriteId);

        await AssertProblemAsync(rejected, HttpStatusCode.BadRequest, "invalid");
        saved.Draft!.Examples.Select(item => item.Track.TrackId).Should().Equal(OtherId, FavoriteId);
    }

    [Test]
    public async Task Toggle_RequiresFreshMetadata_WhenTheSearchHasExpired()
    {
        await RegisterAsync();

        using var response = await Client.PutAsJsonAsync(Path, new
            { revision = 0, action = "toggle", kind = "artist", trackId = "exampleid01" });

        await AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity, "expired");
        (await ReadAsync()).Revision.Should().Be(0);
    }

    [Test]
    public async Task ChangeTaste_RejectsMissingRevision_WhenThereIsNoDraftYet()
    {
        await RegisterAsync();

        using var response = await Client.PutAsJsonAsync(Path, new { action = "skip" });

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
    }

    [Test]
    public async Task ChangeTaste_AcceptsOnlyOneFirstWrite_WhenTwoDevicesStartTogether()
    {
        await RegisterAsync();

        var changes = await Task.WhenAll(Client.PutAsJsonAsync(Path, new { revision = 0, action = "skip" }),
            Client.PutAsJsonAsync(Path, new { revision = 0, action = "toggle", kind = "track", trackId = VideoId }));

        using var accepted = changes.Single(item => item.StatusCode == HttpStatusCode.OK);
        using var rejected = changes.Single(item => item.StatusCode != HttpStatusCode.OK);
        await AssertProblemAsync(rejected, HttpStatusCode.Conflict, "taste_changed");
        (await ReadAsync()).Should().BeEquivalentTo(await accepted.Content.ReadFromJsonAsync<TasteState>());
    }

    [Test]
    public async Task Cards_PreservesTheUnansweredCardAndUndoStack_WhenAnotherDeviceResumes()
    {
        var account = await RegisterAsync();
        Search.Results = [Song("exampleid01", "A", "Mira"), Song("exampleid02", "B", "dayblo")];
        await ToggleAsync(0, FavoriteId);
        var first = await ChangeAsync(1, "cards");
        var saved = await AnswerAsync(2, "less_similar");
        await using var host = CreateApplication();
        using var other = host.CreateClient();
        other.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", account.AccessToken);

        var continued = await other.GetFromJsonAsync<TasteState>(Path);
        using var undo = await other.PutAsJsonAsync(Path, new { revision = 3, action = "undo" });
        undo.EnsureSuccessStatusCode();
        var restored = await ReadAsync();

        first.Draft!.Current!.TrackId.Should().Be("exampleid02");
        continued.Should().BeEquivalentTo(saved);
        saved.Draft!.Current!.TrackId.Should().Be("exampleid01");
        restored.Draft.Should().BeEquivalentTo(first.Draft);
        Search.RequestCount.Should().Be(1);
        Resolver.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task Cards_DemotesDeclinedArtistsUntilUndo_WhenOtherArtistsAreAvailable()
    {
        await RegisterAsync();
        Search.Results =
        [
            Song("exampleid01", "A", "dayblo"), Song("exampleid02", "B", "Dayblo - Topic"),
            Song("exampleid03", "C", "Mira")
        ];
        await ToggleAsync(0, FavoriteId);
        var first = await ChangeAsync(1, "cards");

        var declined = await AnswerAsync(2, "less_similar");
        await ChangeAsync(3, "undo");
        var neutral = await AnswerAsync(4, "unknown");

        first.Draft!.Current!.TrackId.Should().Be("exampleid01");
        declined.Draft!.Current!.TrackId.Should().Be("exampleid03");
        neutral.Draft!.Current!.TrackId.Should().Be("exampleid02");
    }

    [Test]
    public async Task Cards_StopsWithoutRepeats_WhenDiscoveryRunsOut()
    {
        await RegisterAsync();
        await ToggleAsync(0, FavoriteId);
        var state = await ChangeAsync(1, "cards");
        var shown = new HashSet<string> { FavoriteId };

        while (state.Draft!.Current is { } card)
        {
            shown.Add(card.TrackId).Should().BeTrue();
            state = await AnswerAsync(state.Revision, "unknown");
        }

        state.Draft.Answers.Should().NotBeEmpty();
        var saved = await ChangeAsync(state.Revision, "finish");
        saved.Confirmed!.Answers.Should().BeEmpty();
    }

    [Test]
    public async Task Reset_WinsOverAnInFlightCardRequest_WhenTheVersionChanges()
    {
        await RegisterAsync();
        await ToggleAsync(0, FavoriteId);
        Search.Pending = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        Search.Resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var pending = Client.PutAsJsonAsync(Path, new { revision = 1, action = "cards" });
        await Search.Pending.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var reset = await ChangeAsync(1, "reset");
        Search.Resume.SetResult();
        using var stale = await pending;

        await AssertProblemAsync(stale, HttpStatusCode.Conflict, "taste_changed");
        reset.Should().BeEquivalentTo(new TasteState(2, "skipped", null, null));
        (await ReadAsync()).Should().BeEquivalentTo(reset);
    }

    [Test]
    public async Task Finish_LeavesPlayingQueueHistoryAndLikesUntouched_WhenSavingAndResetting()
    {
        await RegisterAsync();
        await PrepareAndActivateAsync();
        using var added = await Client.PostAsJsonAsync("/queue/entries?revision=1", new EnqueueRequest(OtherId, "last"));
        added.EnsureSuccessStatusCode();
        using var liked = await Client.PutAsync($"/collection/likes/{VideoId}", null);
        liked.EnsureSuccessStatusCode();
        var queue = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        var requests = Resolver.RequestCount;

        await ToggleAsync(0, FavoriteId);
        await ChangeAsync(1, "cards");
        await AnswerAsync(2, "less_similar");
        await AnswerAsync(3, "unknown");
        await AnswerAsync(4, "like");
        var saved = await ChangeAsync(5, "finish");
        var afterFinish = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        await ChangeAsync(6, "reset");

        saved.Draft.Should().BeNull();
        saved.Status.Should().Be("completed");
        saved.Confirmed!.Answers.Select(item => item.Answer).Should().Equal("less_similar", "like");
        afterFinish.Should().BeEquivalentTo(queue);
        (await Client.GetFromJsonAsync<PlaybackQueue>("/queue")).Should().BeEquivalentTo(queue);
        (await Client.GetFromJsonAsync<HistoryPage>("/history"))!.Items.Should().BeEmpty();
        (await Client.GetFromJsonAsync<CollectionSnapshot>("/collection"))!.Likes
            .Should().ContainSingle().Which.TrackId.Should().Be(VideoId);
        Resolver.RequestCount.Should().Be(requests);
    }

    [Test]
    public async Task Finish_PreservesTheAnswer_WhenATemporaryExampleIsRemovedDuringEditing()
    {
        await RegisterAsync();
        Search.Results = [Song("exampleid01", "A", "Mira")];
        await SearchAsync("Mira");
        await ToggleAsync(0, FavoriteId);
        await ChangeAsync(1, "cards");
        await AnswerAsync(2, "less_similar");
        var saved = await ChangeAsync(3, "finish");

        await ToggleAsync(4, "exampleid01");
        var cards = await ChangeAsync(5, "cards");
        await ChangeAsync(6, "examples");
        await ToggleAsync(7, "exampleid01");
        var edited = await ChangeAsync(8, "finish");

        cards.Draft!.Answers.Should().BeEmpty();
        edited.Confirmed.Should().BeEquivalentTo(saved.Confirmed);
    }

    [Test]
    public async Task Finish_ReplacesTheAnswer_WhenTheSongRemainsAnExample()
    {
        await RegisterAsync();
        Search.Results = [Song("exampleid01", "A", "Mira")];
        await SearchAsync("Mira");
        await ToggleAsync(0, FavoriteId);
        await ChangeAsync(1, "cards");
        await AnswerAsync(2, "less_similar");
        await ChangeAsync(3, "examples");

        await ToggleAsync(4, "exampleid01");
        var saved = await ChangeAsync(5, "finish");

        saved.Confirmed!.Answers.Should().BeEmpty();
        saved.Confirmed.Examples.Select(item => item.Track.TrackId).Should().Equal(FavoriteId, "exampleid01");
    }

    [Test]
    public async Task Finish_UsesDraftMetadataForWaveStart_WhenTheSearchCacheIsGone()
    {
        var account = await RegisterAsync();
        const string TrackId = "exampleid01";
        Search.Results = [Song(TrackId, "Apricot Sun", "Mira")];
        await SearchAsync("Mira");
        await ToggleAsync(0, TrackId);
        await using var host = CreateApplication();
        using var other = host.CreateClient();
        other.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", account.AccessToken);
        Search.Results = [];

        using var confirmed = await other.PutAsJsonAsync(Path, new { revision = 1, action = "finish" });
        confirmed.EnsureSuccessStatusCode();
        using var start = await other.PostAsJsonAsync("/preparations", new PrepareRequest(new Target("wave")));
        start.EnsureSuccessStatusCode();

        (await start.Content.ReadFromJsonAsync<Preparation>())!.Track.TrackId.Should().Be(TrackId);
        Search.Query.Should().Be(TrackId);
        Resolver.RequestCount.Should().Be(1);
    }

    [Test]
    public async Task StartWave_TriesAnotherSong_WhenTheConfirmedExampleBecomesUnavailable()
    {
        await RegisterAsync();
        await ToggleAsync(0, FavoriteId);
        await ChangeAsync(1, "finish");
        Resolver.FirstFailure = new YouTubeException(YouTubeErrorCode.AudioUnavailable);

        var wave = await PrepareWaveAsync();

        Search.Query.Should().Be(FavoriteId);
        wave.Track.TrackId.Should().NotBe(FavoriteId);
        Resolver.RequestCount.Should().Be(2);
    }

    [Test]
    public async Task StartWave_DemotesSimilarSongsWithoutBlockingPlayback_WhenNegativeAnswersAreConfirmed()
    {
        await RegisterAsync();
        Search.Results = [Song("exampleid01", "A", "Mira"), Song("exampleid02", "B", "Mira"),
            Song("exampleid03", "C", "Neri")];
        await ToggleAsync(0, FavoriteId);
        await ChangeAsync(1, "cards");
        var draft = await AnswerAsync(2, "less_similar");
        await ChangeAsync(3, "finish");

        var wave = await PrepareWaveAsync();
        using var active = await ActivateAsync(wave, 0);
        active.EnsureSuccessStatusCode();
        var queue = (await active.Content.ReadFromJsonAsync<PlaybackQueue>())!;
        using var liked = await Client.PutAsync("/collection/likes/exampleid01", null);
        liked.EnsureSuccessStatusCode();
        var afterLike = await PrepareWaveAsync();

        draft.Draft!.Answers.Single().Track.TrackId.Should().Be("exampleid01");
        queue.Upcoming.First().Track.TrackId.Should().Be("exampleid03");
        afterLike.Track.TrackId.Should().Be("exampleid01");
    }

    [Test]
    public async Task StartWave_UsesOnlyConfirmedExamples_WhenTheSelectionIsBeingEdited()
    {
        await RegisterAsync();
        await ToggleAsync(0, FavoriteId);
        var draft = await PrepareWaveAsync();
        var saved = await ChangeAsync(1, "finish");
        await ToggleAsync(2, FavoriteId);
        var editing = await ToggleAsync(3, OtherId);
        var first = await PrepareWaveAsync();
        var discarded = await ChangeAsync(4, "skip");
        await ChangeAsync(5, "reset");
        var afterReset = await PrepareWaveAsync();

        draft.Track.TrackId.Should().NotBe(FavoriteId);
        editing.Confirmed.Should().BeEquivalentTo(saved.Confirmed);
        editing.Draft!.Examples.Single().Track.TrackId.Should().Be(OtherId);
        discarded.Confirmed.Should().BeEquivalentTo(saved.Confirmed);
        discarded.Draft.Should().BeNull();
        first.Track.TrackId.Should().Be(FavoriteId);
        afterReset.Track.TrackId.Should().NotBe(FavoriteId);
    }

    private static YouTubeSearchResult Song(string id, string title, string artist) =>
        new(id, title, artist, TimeSpan.FromMinutes(3), TrackKinds.Music);

    private async Task<Preparation> PrepareWaveAsync()
    {
        using var response = await Client.PostAsJsonAsync("/preparations", new PrepareRequest(new Target("wave")));
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<Preparation>())!;
    }

    private async Task<SearchPage> SearchAsync(string query)
    {
        using var response = await Client.PostAsJsonAsync(SearchPath, new { query });
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<SearchPage>())!;
    }

    private async Task<TasteState> ReadAsync() => (await Client.GetFromJsonAsync<TasteState>(Path))!;

    private Task<TasteState> ToggleAsync(long revision, string trackId, string kind = "track") =>
        ChangeAsync(revision, "toggle", trackId, kind);

    private Task<TasteState> AnswerAsync(long revision, string answer) =>
        ChangeAsync(revision, "answer", answer: answer);

    private async Task<TasteState> ChangeAsync(
        long revision, string action, string? trackId = null, string? kind = null, string? answer = null)
    {
        using var response = await Client.PutAsJsonAsync(Path, new { revision, action, trackId, kind, answer });
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<TasteState>())!;
    }
}
