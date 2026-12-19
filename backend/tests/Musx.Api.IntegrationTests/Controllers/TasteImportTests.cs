using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Infrastructure.Providers.Yandex.Models;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class TasteImportTests : TasteImportFixture
{
    [Test]
    public async Task Import_RejectsGuests_WithoutQueryingYandex()
    {
        using var guest = await Client.PostAsJsonAsync(Path, All);

        await AssertProblemAsync(guest, HttpStatusCode.Unauthorized, "unauthorized");
        Music.ImportRequests.Should().BeEmpty();
    }

    [Test]
    public async Task Import_RequiresConnection_WhenReadingTheProvider()
    {
        await RegisterAsync();

        using var disconnected = await Client.PostAsJsonAsync(Path, All);

        await AssertProblemAsync(disconnected, HttpStatusCode.UnprocessableEntity, "invalid_source");
        (await Client.GetFromJsonAsync<TasteImportStatus>(Path))!.HasData.Should().BeFalse();
        Music.ImportRequests.Should().BeEmpty();
    }

    [Test]
    public async Task Import_RejectsEmptySelection_WithoutQueryingYandex()
    {
        await ConnectAsync();

        using var response = await Client.PostAsJsonAsync(Path, new { likes = false });

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
        Music.ImportRequests.Should().BeEmpty();
    }

    [Test]
    public async Task Import_DistinguishesFailedEmptyAndPartialCategories_WithoutLosingSuccessfulItems()
    {
        await ConnectAsync();
        Music.ImportPages["likes"] = new YandexImportPage([Item(One)], 2);
        Music.ImportPages["albums"] = new YandexImportPage([]);
        Music.ImportPages["history"] = new YandexImportPage([new("day:42", "", [One], Clock.Now.AddDays(-1))]);

        var result = await ImportAsync(All);

        result.HasData.Should().BeTrue();
        result.Results.Should().BeEquivalentTo(new ImportCategoryResult[]
        {
            new("likes", 1, 0, 2, false), new("albums", 0, 0, 0, false),
            new("playlists", 0, 0, 0, true), new("history", 1, 0, 0, false)
        });
        (await Client.GetFromJsonAsync<HistoryPage>("/history"))!.Items.Should().BeEmpty();
        (await CollectionAsync()).Likes.Should().ContainSingle().Which.TrackId.Should().Be("ym:42");
    }

    [Test]
    public async Task Import_StopsAfterPartialCategory_WhenTrackRequestsAreRateLimited()
    {
        await ConnectAsync();
        SetPages();
        Music.ImportPages["likes"] = new YandexImportPage([Item(One)], 2, RateLimited: true);

        var result = await ImportAsync(All);

        Music.ImportRequests.Should().Equal("likes");
        result.Results.First().Should().Be(new ImportCategoryResult("likes", 1, 0, 2, false));
        result.Results.Where(item => item.Failed).Select(item => item.Category)
            .Should().Equal("playlists", "albums", "history");
        (await CollectionAsync()).Likes.Single().TrackId.Should().Be("ym:42");
    }

    [Test]
    public async Task Import_KeepsCompletedCategories_WhenNextListIsRateLimited()
    {
        await ConnectAsync();
        SetPages();
        Music.RateLimitedCategory = "playlists";

        var result = await ImportAsync(All);

        Music.ImportRequests.Should().Equal("likes", "playlists");
        result.Results.Where(item => item.Failed).Select(item => item.Category)
            .Should().Equal("playlists", "albums", "history");
        (await CollectionAsync()).Likes.Single().TrackId.Should().Be("ym:42");
    }

    [Test]
    public async Task Import_DoesNotRestoreRemovedLikes_WhenImportingAgain()
    {
        var first = await ImportAndRemoveLikeAsync();

        var second = await ImportAsync(new { likes = true });

        first.Results.Single().Should().Be(new ImportCategoryResult("likes", 1, 1, 0, false));
        second.Results.Single().Should().Be(new ImportCategoryResult("likes", 0, 2, 0, false));
        Music.ImportRequests.Should().Equal("likes", "likes");
        (await CollectionAsync()).Likes.Single().TrackId.Should().Be("ym:57");
    }

    [Test]
    public async Task Delete_KeepsLocalLikes_WhenLikedBeforeImportOrRelikedAfterwards()
    {
        await ImportAndRemoveLikeAsync();
        await ImportAsync(new { likes = true });
        using var relike = await Client.PutAsync("/collection/likes/ym:42", null);
        relike.EnsureSuccessStatusCode();

        await DeleteAsync();

        (await CollectionAsync()).Likes.Select(track => track.TrackId).Should().BeEquivalentTo(["ym:42", "ym:57"]);
    }

    [Test]
    public async Task Delete_KeepsExplicitChoices_WhenAnotherDeviceAddsAlreadyImportedTracks()
    {
        await ConnectAsync();
        SetPages();
        await ImportAsync(All);
        var list = (await CollectionAsync()).Playlists.Single();
        using var like = await Client.PutAsync("/collection/likes/ym:42", null);
        using var add = await Client.PutAsync($"/collection/playlists/{list.Id}/tracks/ym:57", null);
        like.EnsureSuccessStatusCode();
        add.EnsureSuccessStatusCode();

        await DeleteAsync();

        var saved = await CollectionAsync();
        saved.Likes.Single().TrackId.Should().Be("ym:42");
        saved.Playlists.Single().Tracks.Single().TrackId.Should().Be("ym:57");
    }

    [Test]
    public async Task Import_ExtendsPlaylists_WithoutRestoringRemovedItemsOrOverwritingLocalChanges()
    {
        await ImportAndEditPlaylistAsync();

        await ImportAsync(new { playlists = true });

        var playlist = (await CollectionAsync()).Playlists.Single();
        playlist.Name.Should().Be("Пробежка");
        playlist.Tracks.Select(track => track.TrackId).Should().Equal("ym:57", "ym:12", "ym:99");
    }

    [Test]
    public async Task Delete_KeepsPlaylistEdits_AfterRepeatedImport()
    {
        await ImportAndEditPlaylistAsync();
        await ImportAsync(new { playlists = true });

        await DeleteAsync();

        var remaining = (await CollectionAsync()).Playlists.Single();
        remaining.Name.Should().Be("Пробежка");
        remaining.Tracks.Single().TrackId.Should().Be("ym:12");
    }

    [Test]
    public async Task Import_PreservesRemovedLists_AndAcceptsNewOnesOnRepeat()
    {
        await ConnectAsync();
        SetPages();
        var lists = new { albums = true, playlists = true };
        await ImportAsync(lists);
        var id = (await CollectionAsync()).Playlists.Single().Id;
        using var removeList = await Client.DeleteAsync($"/collection/playlists/{id}");
        using var removeAlbum = await Client.DeleteAsync("/collection/albums/ya_8");
        removeList.EnsureSuccessStatusCode();
        removeAlbum.EnsureSuccessStatusCode();
        Music.ImportPages["albums"] = new([new("8", "Альбом", [One, Two]), new("9", "Новинки", [Two])]);

        await ImportAsync(lists);

        var saved = await CollectionAsync();
        saved.Playlists.Should().BeEmpty();
        saved.Albums.Should().Equal("ya_9");
        saved.YandexAlbums.Single().Tracks.Single().TrackId.Should().Be("ym:57");
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Import_LeavesQueueIntact_WhenMusicIsPlaying(bool repeat)
    {
        await ConnectAsync();
        SetPages();
        await PrepareAndActivateAsync();
        var before = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        if (repeat)
            await ImportAsync(All);

        await ImportAsync(All);

        (await Client.GetFromJsonAsync<PlaybackQueue>("/queue")).Should().BeEquivalentTo(before);
    }

    [Test]
    public async Task Import_CountsExistingItems_WhenRepeatingAllCategories()
    {
        await ConnectAsync();
        SetPages();
        var first = await ImportAsync(All);

        var second = await ImportAsync(All);

        first.Results.Should().OnlyContain(item => item.Added == 1);
        second.Results.Should().OnlyContain(item => item.Added == 0 && item.Existing == 1);
        var local = await CollectionAsync();
        local.Playlists.Single().Tracks.Select(item => item.TrackId).Should().Equal("ym:57", "ym:42");
        local.YouTubeAlbums.Should().BeEmpty();
        local.YandexAlbums.Single().Tracks.First().Liked.Should().BeTrue();
    }

    [Test]
    public async Task Disconnect_KeepsImportedCollection_WhenConnectionIsRemoved()
    {
        await ConnectAsync();
        SetPages();
        await ImportAsync(All);
        var local = await CollectionAsync();

        using var disconnect = await Client.DeleteAsync(Connection);

        disconnect.EnsureSuccessStatusCode();
        (await CollectionAsync()).Should().BeEquivalentTo(local);
    }

    [Test]
    public async Task Delete_KeepsOwnersImport_WhenAnotherAccountDeletesItsData()
    {
        var owner = await ConnectAsync();
        SetPages();
        await ImportAsync(All);
        await RegisterAsync();
        (await Client.GetFromJsonAsync<TasteImportStatus>(Path))!.HasData.Should().BeFalse();

        await DeleteAsync();

        Authenticate(owner.AccessToken);
        (await Client.GetFromJsonAsync<TasteImportStatus>(Path))!.HasData.Should().BeTrue();
    }

    [Test]
    public async Task Delete_RemovesImportedCollection_AfterDisconnectingYandex()
    {
        await ConnectAsync();
        SetPages();
        await ImportAsync(All);
        using var disconnect = await Client.DeleteAsync(Connection);
        disconnect.EnsureSuccessStatusCode();

        await DeleteAsync();

        var after = await CollectionAsync();
        after.Playlists.Should().BeEmpty();
        after.Albums.Should().BeEmpty();
        after.Likes.Should().BeEmpty();
    }

    [TestCase(new[] { "42", "99" }, new[] { "ym:42", "ym:57", "ym:99" })]
    [TestCase(new[] { "12", "42", "99", "100" }, new[] { "ym:12", "ym:42", "ym:57", "ym:99", "ym:100" })]
    public async Task Import_KeepsAlbumOrder_WhenAnotherImportOmitsAMiddleTrack(string[] received, string[] expected)
    {
        await ConnectAsync();
        Music.ImportPages["albums"] = Album(0, "42", "57", "99");
        await ImportAsync(new { albums = true });
        Music.ImportPages["albums"] = Album(1, received);

        await ImportAsync(new { albums = true });

        var album = (await CollectionAsync()).YandexAlbums.Single();
        album.Tracks.Select(track => track.TrackId).Should().Equal(expected);
    }

    [Test]
    public async Task Prepare_PlaysTracksInSourceOrder_WhenStartingAnImportedAlbum()
    {
        await ImportAlbumAsync();

        var request = new PrepareRequest(new Target("list", ListId: "ya_8"));
        using var response = await Client.PostAsJsonAsync("/preparations", request);
        response.EnsureSuccessStatusCode();
        var prepared = (await response.Content.ReadFromJsonAsync<Preparation>())!;
        using var active = await ActivateAsync(prepared, 0);
        active.EnsureSuccessStatusCode();

        var queue = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        queue!.Current!.Track.TrackId.Should().Be("ym:42");
        queue.Upcoming.Single().Track.TrackId.Should().Be("ym:57");
    }

    [Test]
    public async Task Delete_KeepsAlbumTrack_WhenLikedAfterDisconnectingYandex()
    {
        await ImportAlbumAsync();
        using var disconnect = await Client.DeleteAsync(Connection);
        disconnect.EnsureSuccessStatusCode();
        using var like = await Client.PutAsync("/collection/likes/ym:57", null);
        like.EnsureSuccessStatusCode();

        await DeleteAsync();

        (await CollectionAsync()).Likes.Single().TrackId.Should().Be("ym:57");
    }

    [Test]
    public async Task Import_RejectsExpiredAuthorization_WithoutPersistingData()
    {
        await ConnectAsync();
        Music.Unauthorized = true;

        using var response = await Client.PostAsJsonAsync(Path, All);

        await AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity, "invalid_source");
        (await Client.GetFromJsonAsync<YandexConnection>(Connection))!.Connected.Should().BeFalse();
        (await Client.GetFromJsonAsync<TasteImportStatus>(Path))!.HasData.Should().BeFalse();
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Import_DiscardsLateResponse_AfterDeletionOrDisconnect(bool delete)
    {
        await ConnectAsync();
        SetPages();
        Music.ImportStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Music.ResumeImport = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var import = Client.PostAsJsonAsync(Path, All);
        await Music.ImportStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using var concurrent = await Client.PostAsJsonAsync(Path, All);
        await AssertProblemAsync(concurrent, HttpStatusCode.TooManyRequests, "rate_limited");

        using var change = await Client.DeleteAsync(delete ? Path : Connection);
        change.EnsureSuccessStatusCode();
        Music.ResumeImport.SetResult();
        using var response = await import;

        if (delete)
            await AssertProblemAsync(response, HttpStatusCode.Conflict, "taste_changed");
        else
            await AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity, "invalid_source");

        (await Client.GetFromJsonAsync<TasteImportStatus>(Path))!.HasData.Should().BeFalse();
        (await CollectionAsync()).Likes.Should().BeEmpty();
    }

    private async Task DeleteAsync()
    {
        using var response = await Client.DeleteAsync(Path);
        response.EnsureSuccessStatusCode();
        (await response.Content.ReadFromJsonAsync<TasteImportStatus>())!.HasData.Should().BeFalse();
        (await Client.GetFromJsonAsync<TasteImportStatus>(Path))!.HasData.Should().BeFalse();
    }
}
