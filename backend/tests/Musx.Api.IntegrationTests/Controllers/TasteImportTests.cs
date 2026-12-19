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
    private static readonly TasteImportRequest All = new(true, true, true, true);
    private static readonly YandexTrack One = Song("42");
    private static readonly YandexTrack Two = Song("57");

    [Test]
    public async Task Import_RequiresAnAccountAndConnection_OnlyForReadingTheProvider()
    {
        using var guest = await Client.PostAsJsonAsync(Path, All);
        await AssertProblemAsync(guest, HttpStatusCode.Unauthorized, "unauthorized");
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
    public async Task Import_DoesNotRestoreRemovedLikes_AndPreservesLocallyAddedLikesDuringCleanup()
    {
        await ConnectAsync();
        Music.ImportPages["likes"] = new YandexImportPage([Item(One), Item(Two)]);
        using var like = await Client.PutAsync("/collection/likes/ym:57", null);
        like.EnsureSuccessStatusCode();
        var first = await ImportAsync(new { likes = true });
        first.Results.Single().Should().Be(new ImportCategoryResult("likes", 1, 1, 0, false));
        using var remove = await Client.DeleteAsync("/collection/likes/ym:42");
        remove.EnsureSuccessStatusCode();

        var second = await ImportAsync(new { likes = true });

        second.Results.Single().Should().Be(new ImportCategoryResult("likes", 0, 2, 0, false));
        Music.ImportRequests.Should().Equal("likes", "likes");
        (await CollectionAsync()).Likes.Single().TrackId.Should().Be("ym:57");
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
        await ConnectAsync();
        Music.ImportPages["playlists"] = new YandexImportPage([new("7:1", "Спорт", [One, Two])]);
        await ImportAsync(new { playlists = true });
        var id = (await CollectionAsync()).Playlists.Single().Id;
        var path = $"/collection/playlists/{id}";
        using var rename = await Client.PatchAsJsonAsync(path, new { name = "Пробежка" });
        using var remove = await Client.DeleteAsync(path + "/tracks/ym:42");
        using var add = await Client.PutAsync(path + "/tracks/ym:12", null);
        rename.EnsureSuccessStatusCode();
        remove.EnsureSuccessStatusCode();
        add.EnsureSuccessStatusCode();
        Music.ImportPages["playlists"] = new YandexImportPage([new("7:1", "Спорт", [One, Two, Song("99")])]);

        await ImportAsync(new { playlists = true });

        var playlist = (await CollectionAsync()).Playlists.Single();
        playlist.Name.Should().Be("Пробежка");
        playlist.Tracks.Select(track => track.TrackId).Should().Equal("ym:57", "ym:12", "ym:99");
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

    [Test]
    public async Task Import_KeepsDataWhenDisconnected_AndDeletesOnlyTheOwnersImport()
    {
        var owner = await ConnectAsync();
        SetPages();
        await PrepareAndActivateAsync();
        var before = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        var first = await ImportAsync(All);

        var second = await ImportAsync(All);

        first.Results.Should().OnlyContain(item => item.Added == 1);
        second.Results.Should().OnlyContain(item => item.Added == 0 && item.Existing == 1);
        (await Client.GetFromJsonAsync<PlaybackQueue>("/queue")).Should().BeEquivalentTo(before);
        var local = await CollectionAsync();
        local.Playlists.Single().Tracks.Select(item => item.TrackId).Should().Equal("ym:57", "ym:42");
        local.YouTubeAlbums.Should().BeEmpty();
        local.YandexAlbums.Single().Tracks.First().Liked.Should().BeTrue();

        using var disconnect = await Client.DeleteAsync(Connection);
        disconnect.EnsureSuccessStatusCode();
        (await CollectionAsync()).Should().BeEquivalentTo(local);
        await RegisterAsync();
        (await Client.GetFromJsonAsync<TasteImportStatus>(Path))!.HasData.Should().BeFalse();
        await DeleteAsync();
        Authenticate(owner.AccessToken);
        (await Client.GetFromJsonAsync<TasteImportStatus>(Path))!.HasData.Should().BeTrue();

        await DeleteAsync();

        var after = await CollectionAsync();
        after.Playlists.Should().BeEmpty();
        after.Albums.Should().BeEmpty();
        after.Likes.Should().BeEmpty();
    }

    [Test]
    public async Task Import_PlaysSavedAlbumInOrder_AndAllowsLikingTracksAfterDisconnect()
    {
        await ConnectAsync();
        Music.ImportPages["albums"] = new YandexImportPage([new("8", "Лето", [One, Two])]);
        await ImportAsync(new { albums = true });

        var request = new PrepareRequest(new Target("list", ListId: "ya_8"));
        using var response = await Client.PostAsJsonAsync("/preparations", request);
        response.EnsureSuccessStatusCode();
        var prepared = (await response.Content.ReadFromJsonAsync<Preparation>())!;
        using var active = await ActivateAsync(prepared, 0);
        active.EnsureSuccessStatusCode();

        var queue = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        queue!.Current!.Track.TrackId.Should().Be("ym:42");
        queue.Upcoming.Single().Track.TrackId.Should().Be("ym:57");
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

    private void SetPages()
    {
        Music.ImportPages["likes"] = new YandexImportPage([Item(One)]);
        Music.ImportPages["playlists"] = new YandexImportPage([new("7:1", "Плейлист", [Two, One])]);
        Music.ImportPages["albums"] = new YandexImportPage([new("8", "Альбом", [One, Two])]);
        Music.ImportPages["history"] = new YandexImportPage([new("day:42", "", [One], Clock.Now.AddDays(-1))]);
    }

    private async Task DeleteAsync()
    {
        using var response = await Client.DeleteAsync(Path);
        response.EnsureSuccessStatusCode();
        (await response.Content.ReadFromJsonAsync<TasteImportStatus>())!.HasData.Should().BeFalse();
        (await Client.GetFromJsonAsync<TasteImportStatus>(Path))!.HasData.Should().BeFalse();
    }

    private async Task<CollectionSnapshot> CollectionAsync() =>
        (await Client.GetFromJsonAsync<CollectionSnapshot>("/collection"))!;

    private static YandexImportItem Item(YandexTrack track) => new(track.Id, track.Title, [track]);

    private static YandexTrack Song(string id) =>
        new(id, "Песня " + id, "Артист " + id, TimeSpan.FromMinutes(3), null);
}
