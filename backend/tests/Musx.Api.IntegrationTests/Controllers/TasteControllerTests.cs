using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Core.Playback;
using Musx.Infrastructure.Persistence;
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
    public async Task Toggle_KeepsEveryExample_WhenSelectingArtistsAndTheirTracks()
    {
        await RegisterAsync();
        await ToggleAsync(0, VideoId, "artist");
        await ToggleAsync(1, OtherId);

        await ToggleAsync(2, VideoId);
        await ToggleAsync(3, FavoriteId);
        await ToggleAsync(4, OtherId, "artist");
        var saved = await ChangeAsync(5, "finish");

        saved.Confirmed!.Examples.Select(item => (item.Kind, item.Track.TrackId)).Should().Equal(
            ("artist", VideoId), ("track", OtherId), ("track", VideoId), ("track", FavoriteId), ("artist", OtherId));
    }

    [Test]
    public async Task Rate_PreservesTrackRatings_WhenRemovingTheirArtist()
    {
        await RegisterAsync();
        await RateAsync(0, VideoId, "like", "artist");
        await RateAsync(1, VideoId, "less_similar");
        await RateAsync(2, FavoriteId, "like");

        await RateAsync(3, VideoId, "unknown", "artist");
        var saved = await ChangeAsync(4, "finish");

        saved.Confirmed!.Examples.Should().ContainSingle().Which.Track.TrackId.Should().Be(FavoriteId);
        var answer = saved.Confirmed.Answers.Should().ContainSingle().Which;
        answer.Track.TrackId.Should().Be(VideoId);
        answer.Answer.Should().Be("less_similar");
    }

    [Test]
    public async Task Rate_KeepsASingleRating_WhenTheSameRecordingOrArtistIsSelectedAgain()
    {
        await RegisterAsync();
        Search.Results = [Song("exampleid01", "Star", "Mira")];
        await SearchAsync("Star");
        await RateAsync(0, "exampleid01", "like");
        await RateAsync(1, "exampleid01", "like", "artist");
        Search.Results = [Song("exampleid02", "Star (Audio)", "Mira - Topic")];
        await SearchAsync("Mira");

        await RateAsync(2, "exampleid02", "like", "artist");
        var repeated = await RateAsync(3, "exampleid02", "like");
        await RateAsync(4, "exampleid02", "less_similar");
        var saved = await ChangeAsync(5, "finish");

        repeated.Draft!.Examples.Select(item => item.Kind).Should().BeEquivalentTo("track", "artist");
        saved.Confirmed!.Examples.Should().ContainSingle().Which.Kind.Should().Be("artist");
        saved.Confirmed.Answers.Should().ContainSingle().Which.Answer.Should().Be("less_similar");
    }

    [Test]
    public async Task Rate_MovesSavedExamplesAndCardAnswers_WhenTheSearchCacheIsGone()
    {
        var account = await RegisterAsync();
        Search.Results = [Song("exampleid01", "Star", "Mira")];
        await SearchAsync("Mira");
        await ToggleAsync(0, "exampleid01");
        Search.Results = [Song("exampleid02", "Shoreline", "Neri")];
        await ChangeAsync(1, "cards");
        await AnswerAsync(2, "less_similar");
        var saved = await ChangeAsync(3, "finish");
        await using var host = CreateApplication();
        using var other = host.CreateClient();
        other.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", account.AccessToken);

        using var move = await other.PutAsJsonAsync(Path, new
            { revision = 4, action = "rate", kind = "track", trackId = "exampleid01", answer = "less_similar" });
        move.EnsureSuccessStatusCode();
        using var restore = await other.PutAsJsonAsync(Path, new
            { revision = 5, action = "rate", kind = "track", trackId = "exampleid02", answer = "like" });
        restore.EnsureSuccessStatusCode();
        var editing = await ReadAsync();
        var undone = await RateAsync(6, "exampleid01", "like");
        var discarded = await ChangeAsync(7, "skip");

        editing.Confirmed.Should().BeEquivalentTo(saved.Confirmed);
        editing.Draft!.Examples.Should().ContainSingle().Which.Track.Title.Should().Be("Shoreline");
        editing.Draft.Answers.Should().ContainSingle().Which.Track.Title.Should().Be("Star");
        undone.Draft!.Examples.Select(item => item.Track.Title).Should().BeEquivalentTo("Shoreline", "Star");
        undone.Draft.Answers.Should().BeEmpty();
        discarded.Confirmed.Should().BeEquivalentTo(saved.Confirmed);
        discarded.Draft.Should().BeNull();
    }

    [TestCase("artist", "less_similar", VideoId)]
    [TestCase("track", null, VideoId)]
    [TestCase("track", "like", null)]
    [TestCase(null, "like", VideoId)]
    public async Task Rate_RejectsInvalidRatings_WithoutStartingADraft(string? kind, string? answer, string? trackId)
    {
        await RegisterAsync();

        using var response = await Client.PutAsJsonAsync(Path, new { revision = 0, action = "rate", kind, trackId, answer });

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
        (await ReadAsync()).Revision.Should().Be(0);
    }

    [Test]
    public async Task UndoTransfer_RestoresTheOriginalOrder_WhenTheFirstExampleWasMoved()
    {
        await RegisterAsync();
        await RateAsync(0, VideoId, "like");
        await RateAsync(1, OtherId, "like");
        await RateAsync(2, FavoriteId, "like");
        var before = await RateAsync(3, OtherId, "like", "artist");
        await RateAsync(4, VideoId, "less_similar");
        var draft = await Client.GetStringAsync(Path);

        var restored = await ChangeAsync(5, "undo_transfer");
        using var repeated = await Client.PutAsJsonAsync(Path, new { revision = 6, action = "undo_transfer" });

        draft.Should().NotContain("lastTransfer");
        restored.Draft.Should().BeEquivalentTo(before.Draft, options => options.WithStrictOrdering());
        await AssertProblemAsync(repeated, HttpStatusCode.BadRequest, "invalid");
    }

    [TestCase("like", "less_similar")]
    [TestCase("less_similar", "like")]
    public async Task UndoTransfer_RestoresTheCardAnswer_WhenTheTrackCameFromCards(string rating, string target)
    {
        await RegisterAsync();
        var cards = await ChangeAsync(0, "cards");
        var id = cards.Draft!.Current!.TrackId;
        await AnswerAsync(1, rating);
        await AnswerAsync(2, "like");
        var before = await ChangeAsync(3, "examples");
        await RateAsync(4, id, target);

        var restored = await ChangeAsync(5, "undo_transfer");

        restored.Draft.Should().BeEquivalentTo(before.Draft, options => options.WithStrictOrdering());
    }

    [Test]
    public async Task UndoTransfer_RejectsAnOlderTransfer_AfterAnotherEdit()
    {
        await RegisterAsync();
        await RateAsync(0, VideoId, "like");
        await RateAsync(1, VideoId, "less_similar");
        var latest = await RateAsync(2, OtherId, "like");

        using var response = await Client.PutAsJsonAsync(Path, new { revision = 3, action = "undo_transfer" });

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
        (await ReadAsync()).Should().BeEquivalentTo(latest);
    }

    [Test]
    public async Task Rate_RejectsATrackFromAnotherAccount_WithoutItsOwnSearch()
    {
        await RegisterAsync();
        Search.Results = [Song("exampleid01", "Star", "Mira")];
        await SearchAsync("Mira");
        await RateAsync(0, "exampleid01", "less_similar");
        await ChangeAsync(1, "finish");
        await RegisterAsync();

        using var response = await Client.PutAsJsonAsync(Path, new
            { revision = 0, action = "rate", kind = "track", trackId = "exampleid01", answer = "like" });

        await AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity, "expired");
        (await ReadAsync()).Should().BeEquivalentTo(new TasteState(0, "new", null, null));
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
    public async Task Cards_UsesTheReserveAndSavesCardAnswers_WithoutExamples()
    {
        await RegisterAsync();

        var first = await ChangeAsync(0, "cards");
        var second = await AnswerAsync(1, "less_similar");
        await AnswerAsync(2, "like");
        var saved = await ChangeAsync(3, "finish");

        first.Draft!.Current!.TrackId.Should().Be(VideoId);
        second.Draft!.Current!.TrackId.Should().Be(OtherId);
        saved.Confirmed!.Examples.Should().BeEmpty();
        saved.Confirmed.Answers.Select(item => item.Answer).Should().Equal("less_similar", "like");
        Resolver.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task Cards_DemotesTheDeclinedArtist_WhenOnlyNegativeRatingsAreSaved()
    {
        await RegisterAsync();
        await RateAsync(0, FavoriteId, "less_similar");
        var saved = await ChangeAsync(1, "finish");

        var cards = await ChangeAsync(2, "cards");

        saved.Confirmed!.Examples.Should().BeEmpty();
        saved.Confirmed.Answers.Should().ContainSingle().Which.Answer.Should().Be("less_similar");
        cards.Draft!.Current!.TrackId.Should().Be(OtherId);
        Search.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task Undo_StopsAtTheFirstCard_WhenReopeningCardsWithSavedAndManualRatings()
    {
        await RegisterAsync();
        await ChangeAsync(0, "cards");
        await AnswerAsync(1, "like");
        await ChangeAsync(2, "finish");
        await RateAsync(3, FavoriteId, "less_similar");
        await ChangeAsync(4, "cards");
        await AnswerAsync(5, "unknown");
        await ChangeAsync(6, "examples");
        var reopened = await ChangeAsync(7, "cards");
        await AnswerAsync(8, "like");
        var answered = await AnswerAsync(9, "less_similar");

        await ChangeAsync(10, "undo");
        var restored = await ChangeAsync(11, "undo");
        using var rejected = await Client.PutAsJsonAsync(Path, new { revision = 12, action = "undo" });

        answered.Draft!.UndoCount.Should().Be(2);
        restored.Draft!.UndoCount.Should().Be(0);
        restored.Draft.Should().BeEquivalentTo(reopened.Draft);
        await AssertProblemAsync(rejected, HttpStatusCode.BadRequest, "invalid");
        (await ReadAsync()).Should().BeEquivalentTo(restored);
    }

    [Test]
    public async Task Cards_ResumesWithThePreviousAnswers_WhenTheDraftPredatesUndoCount()
    {
        var account = await RegisterAsync();
        await ToggleAsync(0, FavoriteId);
        await ChangeAsync(1, "cards");
        var draft = (await AnswerAsync(2, "like")).Draft!;
        await using var host = CreateApplication();
        using var scope = host.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await database.TastePreferences.FindAsync(account.Profile.UserId);
        row!.Draft = JsonSerializer.Serialize(new { draft.Step, draft.Examples, draft.Current, draft.Answers });
        await database.SaveChangesAsync();

        var resumed = await ReadAsync();
        await AnswerAsync(3, "less_similar");
        var restored = await ChangeAsync(4, "undo");

        resumed.Draft.Should().BeEquivalentTo(draft with { UndoCount = 0 });
        restored.Draft.Should().BeEquivalentTo(resumed.Draft);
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
    public async Task Finish_AllowsClearingBothLists_WhenRemovingExamplesAndCardAnswers()
    {
        await RegisterAsync();
        await ToggleAsync(0, FavoriteId);
        var cards = await ChangeAsync(1, "cards");
        await AnswerAsync(2, "like");
        await ChangeAsync(3, "finish");

        await RateAsync(4, FavoriteId, "unknown");
        await RateAsync(5, cards.Draft!.Current!.TrackId, "unknown");
        var saved = await ChangeAsync(6, "finish");

        saved.Status.Should().Be("completed");
        saved.Draft.Should().BeNull();
        saved.Confirmed!.Examples.Should().BeEmpty();
        saved.Confirmed.Answers.Should().BeEmpty();
        (await ReadAsync()).Should().BeEquivalentTo(saved);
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

    [TestCase(true, false, "exampleid03")]
    [TestCase(true, true, "exampleid01")]
    [TestCase(false, false, "exampleid01")]
    public async Task StartWave_PrefersAnotherSongToTheExampleAndItsCopy_UnlessTheListenerPickedTheExample(
        bool hasAlternative, bool explicitChoice, string expectedId)
    {
        await RegisterAsync();
        var example = Song("exampleid01", "Apricot Sun", "Mira");
        Search.Results = [example];
        await SearchAsync("Mira");
        await ToggleAsync(0, example.VideoId);
        await ChangeAsync(1, "finish");
        var copy = Song("exampleid02", "Apricot Sun (Audio)", "Mira - Topic");
        var similar = Song("exampleid03", "Blue", "Neri");
        Search.Results = hasAlternative ? [example, copy, similar] : [copy];

        var request = new PrepareRequest(new Target("wave", TrackId: explicitChoice ? example.VideoId : null));
        using var response = await Client.PostAsJsonAsync("/preparations", request);
        response.EnsureSuccessStatusCode();

        (await response.Content.ReadFromJsonAsync<Preparation>())!.Track.TrackId.Should().Be(expectedId);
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

    [TestCase(true)]
    [TestCase(false)]
    public async Task StartWave_DemotesSimilarSongsWithoutRemovingTheLike_WhenBothRatingsAreConfirmed(bool likeFirst)
    {
        await RegisterAsync();
        const string LikePath = "/collection/likes/" + OtherId;
        if (likeFirst)
        {
            using var liked = await Client.PutAsync(LikePath, null);
            liked.EnsureSuccessStatusCode();
        }
        await RateAsync(0, OtherId, "less_similar");
        await ChangeAsync(1, "finish");
        if (!likeFirst)
        {
            using var liked = await Client.PutAsync(LikePath, null);
            liked.EnsureSuccessStatusCode();
        }
        Search.Results = [Song("exampleid02", "B", "TImeflies4850"), Song("exampleid03", "C", "Neri")];
        using var mode = await Client.PatchAsJsonAsync("/settings?revision=0",
            new { recommendations = new { balance = WaveModes.Familiar } });
        mode.EnsureSuccessStatusCode();

        var wave = await PrepareWaveAsync();
        var mood = new PrepareRequest(new Target("wave", MoodId: "focus"));
        using var both = await Client.PostAsJsonAsync("/preparations", mood);
        both.EnsureSuccessStatusCode();
        using var removed = await Client.DeleteAsync(LikePath);
        removed.EnsureSuccessStatusCode();
        using var tasteOnly = await Client.PostAsJsonAsync("/preparations", mood);
        tasteOnly.EnsureSuccessStatusCode();
        using var restored = await Client.PutAsync(LikePath, null);
        restored.EnsureSuccessStatusCode();
        await RateAsync(2, OtherId, "unknown");
        await ChangeAsync(3, "finish");
        using var likeOnly = await Client.PostAsJsonAsync("/preparations", mood);
        likeOnly.EnsureSuccessStatusCode();

        wave.Track.TrackId.Should().Be(OtherId);
        (await both.Content.ReadFromJsonAsync<Preparation>())!.Track.TrackId.Should().Be("exampleid03");
        (await tasteOnly.Content.ReadFromJsonAsync<Preparation>())!.Track.TrackId.Should().Be("exampleid03");
        (await likeOnly.Content.ReadFromJsonAsync<Preparation>())!.Track.TrackId.Should().Be("exampleid02");
        (await Client.GetFromJsonAsync<CollectionSnapshot>("/collection"))!.Likes.Single().TrackId.Should().Be(OtherId);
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

    private Task<TasteState> RateAsync(long revision, string trackId, string answer, string kind = "track") =>
        ChangeAsync(revision, "rate", trackId, kind, answer);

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
