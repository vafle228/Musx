using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Core.Entities;
using Musx.Core.Playback;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class CollectionControllerTests : AccountFixture
{
    private const string MixId = "uhC9fC6YXfk";
    private const string SearchId = "newTrack001";
    private const string YandexId = "ym:42";
    private const string PlaylistId = "PLabcdefghijklmnop";
    private const string AlbumKey = "yt_" + PlaylistId;
    private const string AlbumPath = "/collection/albums/" + AlbumKey;

    [Test]
    public async Task LikeTrack_PreservesSearchMetadata_OnAnotherHost()
    {
        var session = await RegisterAsync();
        Search.Results = [new(SearchId, "DJ set", "Музыкант", TimeSpan.FromHours(2), "mix")];
        using var search = await Client.PostAsJsonAsync("/search", new { query = "DJ" });
        search.EnsureSuccessStatusCode();
        await PutAsync($"/collection/likes/{SearchId}");
        await using var host = CreateApplication();
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);

        var snapshot = await client.GetFromJsonAsync<CollectionSnapshot>("/collection");

        var track = snapshot!.Likes.Should().ContainSingle().Which;
        track.TrackId.Should().Be(SearchId);
        track.Liked.Should().BeTrue();
        track.Title.Should().Be("DJ set");
        track.Artist.Should().Be("Музыкант");
        track.Kind.Should().Be("mix");
        track.Sources.Should().ContainSingle().Which.Should().Be(new Source($"yt_{SearchId}", 7_200_000));
        Resolver.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task AddPlaylistTrack_UsesSavedLike_WhenYandexIsDisconnected()
    {
        var session = await RegisterAsync();
        await SaveYandexTrackAsync(session.Profile.UserId);
        var id = await CreatePlaylistAsync();

        var result = await PutAsync($"/collection/playlists/{id}/tracks/{YandexId}");

        var track = result.Playlists.Single().Tracks.Should().ContainSingle().Which;
        track.Should().BeEquivalentTo(result.Likes.Single());
        track.TrackId.Should().Be(YandexId);
    }

    [Test]
    public async Task LikeTrack_UsesSavedPlaylist_WhenYandexIsDisconnected()
    {
        var session = await RegisterAsync();
        var id = await CreatePlaylistAsync();
        await SaveYandexTrackAsync(session.Profile.UserId, id);

        var result = await PutAsync($"/collection/likes/{YandexId}");

        var track = result.Likes.Should().ContainSingle().Which;
        track.Should().BeEquivalentTo(result.Playlists.Single().Tracks.Single());
        track.TrackId.Should().Be(YandexId);
    }

    [Test]
    public async Task LikeTrack_RequiresConnection_WhenYandexTrackBelongsOnlyToAnotherListener()
    {
        var session = await RegisterAsync();
        await SaveYandexTrackAsync(session.Profile.UserId);
        await RegisterAsync();

        using var response = await Client.PutAsync($"/collection/likes/{YandexId}", null);

        await AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity, "invalid_source");
    }

    [Test]
    public async Task LikeTrack_KeepsOneRow_WhenConcurrentDevicesSendTheSameRequest()
    {
        await RegisterAsync();
        var path = $"/collection/likes/{VideoId}";

        var responses = await Task.WhenAll(PutAsync(path), PutAsync(path), PutAsync(path));

        responses.Should().OnlyContain(result => result.Likes.Length == 1);
        var snapshot = await Client.GetFromJsonAsync<CollectionSnapshot>("/collection");
        snapshot!.Likes.Should().ContainSingle().Which.TrackId.Should().Be(VideoId);
    }

    [Test]
    public async Task LikeTrack_DoesNotInsertAnything_WhenYouTubeRejectsTheVideo()
    {
        await RegisterAsync();
        Resolver.Failure = new YouTubeException(YouTubeErrorCode.AudioUnavailable);

        using var response = await Client.PutAsync($"/collection/likes/{SearchId}", null);

        await AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity, "track_unavailable");
        var snapshot = await Client.GetFromJsonAsync<CollectionSnapshot>("/collection");
        snapshot!.Likes.Should().BeEmpty();
    }

    [Test]
    public async Task UnlikeTrack_PreservesMembership_InEveryPlaylist()
    {
        await RegisterAsync();
        await PutAsync($"/collection/likes/{VideoId}");
        var first = await CreatePlaylistAsync();
        await PutAsync($"/collection/playlists/{first}/tracks/{VideoId}");
        var second = await CreatePlaylistAsync();
        var before = await PutAsync($"/collection/playlists/{second}/tracks/{VideoId}");

        using var response = await Client.DeleteAsync($"/collection/likes/{VideoId}");
        var after = await ReadAsync(response);

        before.Playlists.Should().OnlyContain(list => list.Tracks.Single().Liked);
        after.Likes.Should().BeEmpty();
        after.Playlists.Select(list => list.Id).Should().Equal(second, first);
        after.Playlists.Should().OnlyContain(list => !list.Tracks.Single().Liked && list.Tracks.Single().TrackId == VideoId);
    }

    [Test]
    public async Task RenamePlaylist_PreservesTrackOrder_WhenAddingExistingTrackAgain()
    {
        await RegisterAsync();
        var id = await CreatePlaylistAsync();
        var path = $"/collection/playlists/{id}";
        await PutAsync($"{path}/tracks/{VideoId}");
        await PutAsync($"{path}/tracks/{MixId}");
        await PutAsync($"{path}/tracks/{VideoId}");

        using var response = await Client.PatchAsJsonAsync(path, new { name = "  На вечер  " });
        var list = (await ReadAsync(response)).Playlists.Single();

        list.Name.Should().Be("На вечер");
        list.Tracks.Select(track => track.TrackId).Should().Equal(VideoId, MixId);
    }

    [Test]
    public async Task RemovePlaylistTrack_OnlyRemovesTheSelectedSong_WithLikesUnchanged()
    {
        await RegisterAsync();
        var id = await CreatePlaylistAsync();
        var path = $"/collection/playlists/{id}/tracks";
        await PutAsync($"/collection/likes/{MixId}");
        await PutAsync($"{path}/{VideoId}");
        await PutAsync($"{path}/{MixId}");

        using var response = await Client.DeleteAsync($"{path}/{MixId}");
        var result = await ReadAsync(response);

        result.Likes.Should().ContainSingle().Which.TrackId.Should().Be(MixId);
        result.Playlists.Single().Tracks.Should().ContainSingle().Which.TrackId.Should().Be(VideoId);
    }

    [Test]
    public async Task DeletePlaylist_RemovesOnlyThisPlaylist_WhenTheTrackIsAlsoLiked()
    {
        await RegisterAsync();
        var id = await CreatePlaylistAsync();
        await PutAsync($"/collection/playlists/{id}/tracks/{VideoId}");
        await PutAsync($"/collection/likes/{VideoId}");

        using var response = await Client.DeleteAsync($"/collection/playlists/{id}");
        var result = await ReadAsync(response);

        result.Playlists.Should().BeEmpty();
        result.Likes.Should().ContainSingle().Which.TrackId.Should().Be(VideoId);
    }

    [TestCase("")]
    [TestCase("   ")]
    [TestCase("Вечер\0")]
    public async Task CreatePlaylist_RejectsInvalidName_BeforeSaving(string name)
    {
        await RegisterAsync();

        using var response = await Client.PostAsJsonAsync("/collection/playlists", new { name });

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
    }

    [TestCase("/collection/likes/short")]
    [TestCase("/collection/albums/Unknown")]
    [TestCase("/collection/albums/yt_RDabcdefghijklmnop")]
    [TestCase(AlbumPath + "%26v=other")]
    public async Task Save_RejectsInvalidKey_WithoutResolvingAudio(string path)
    {
        await RegisterAsync();

        using var response = await Client.PutAsync(path, null);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
        Resolver.RequestCount.Should().Be(0);
        Search.AlbumId.Should().BeNull();
    }

    [Test]
    public async Task SaveAlbum_UsesSavedMetadata_WhenLikingATrackAfterImport()
    {
        await RegisterAsync();
        Search.Results = [new(SearchId, "Песня", "Артист", TimeSpan.FromMinutes(3), "music")];
        await PutAsync(AlbumPath);
        Search.Failure = new YouTubeException(YouTubeErrorCode.ProviderUnavailable);
        Resolver.Failure = Search.Failure;
        await PutAsync(AlbumPath);

        var result = await PutAsync($"/collection/likes/{SearchId}");

        Search.AlbumId.Should().Be(PlaylistId);
        result.Albums.Should().Equal(AlbumKey);
        var album = result.YouTubeAlbums.Should().ContainSingle().Which;
        album.Id.Should().Be(AlbumKey);
        album.Name.Should().Be("Альбом");
        var song = album.Tracks.Should().ContainSingle().Which;
        song.Liked.Should().BeTrue();
        song.Artist.Should().Be("Артист");
        result.Likes.Should().ContainSingle().Which.Should().BeEquivalentTo(song);
        Resolver.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task LikeTrack_PreservesImportedMixKind_WhenPlayingTheTrackSeparately()
    {
        await RegisterAsync();
        Search.Results = [new(SearchId, "Сет", "DJ", TimeSpan.FromHours(1), "mix")];
        await PutAsync(AlbumPath);
        await StartAsync(new Target("track", TrackId: SearchId));

        var result = await PutAsync($"/collection/likes/{SearchId}");

        var liked = result.Likes.Should().ContainSingle().Which;
        liked.Kind.Should().Be("mix");
        liked.Should().BeEquivalentTo(result.YouTubeAlbums.Single().Tracks.Single());
        Resolver.RequestCount.Should().Be(1);
    }

    [Test]
    public async Task ActivateAlbum_PreservesTrackOrder_WhenPlayingSavedYouTubeAlbum()
    {
        await RegisterAsync();
        Search.Results =
        [
            new(SearchId, "Начало", "Артист", TimeSpan.FromMinutes(3), "music"),
            new(MixId, "Сет", "DJ", TimeSpan.FromHours(1), "mix")
        ];
        await PutAsync(AlbumPath);

        var queue = await StartAsync(new Target("list", ListId: AlbumKey));

        queue.Current!.Track.TrackId.Should().Be(SearchId);
        queue.Upcoming.Should().ContainSingle().Which.Track.TrackId.Should().Be(MixId);
        queue.WaveActive.Should().BeFalse();
    }

    [Test]
    public async Task RemoveAlbum_DropsMetadataAndKeepsDemoAlbum_WhenImportIsDeleted()
    {
        await RegisterAsync();
        Search.Results = [new(SearchId, "Песня", "Артист", TimeSpan.FromMinutes(3), "music")];
        await PutAsync("/collection/albums/Resonance");
        await PutAsync(AlbumPath);

        using var response = await Client.DeleteAsync(AlbumPath);
        var after = await ReadAsync(response);

        after.Albums.Should().Equal("Resonance");
        after.YouTubeAlbums.Should().BeEmpty();
    }

    [Test]
    public async Task PrepareAlbum_HidesSavedMetadata_ForAnotherAccount()
    {
        await RegisterAsync();
        Search.Results = [new(SearchId, "Песня", "Артист", TimeSpan.FromMinutes(3), "music")];
        await PutAsync(AlbumPath);
        await RegisterAsync();
        var request = new PrepareRequest(new Target("list", ListId: AlbumKey));

        using var response = await Client.PostAsJsonAsync("/preparations", request);

        await AssertProblemAsync(response, HttpStatusCode.NotFound, "not_found");
        Resolver.RequestCount.Should().Be(0);
    }

    [TestCase(YouTubeErrorCode.AlbumTooLong, HttpStatusCode.UnprocessableEntity, "album_too_long")]
    [TestCase(YouTubeErrorCode.AudioUnavailable, HttpStatusCode.UnprocessableEntity, "track_unavailable")]
    [TestCase(YouTubeErrorCode.InvalidResponse, HttpStatusCode.ServiceUnavailable, "provider_unavailable")]
    public async Task SaveAlbum_FailsWithoutSaving_WhenImportIsRejected(
        YouTubeErrorCode code, HttpStatusCode status, string error)
    {
        await RegisterAsync();
        Search.Failure = new YouTubeException(code, new IOException("private detail"));

        using var response = await Client.PutAsync(AlbumPath, null);

        var problem = await AssertProblemAsync(response, status, error);
        problem.GetRawText().Should().NotContain("private detail");
        var snapshot = await Client.GetFromJsonAsync<CollectionSnapshot>("/collection");
        snapshot!.Albums.Should().BeEmpty();
    }

    [Test]
    public async Task RemoveSavedAlbum_PreservesOtherAlbums_WhenAnAlbumWasSavedTwice()
    {
        await RegisterAsync();
        const string Path = "/collection/albums/Low%20Season";
        await PutAsync(Path);
        await PutAsync("/collection/albums/Resonance");
        var before = await PutAsync(Path);

        using var response = await Client.DeleteAsync(Path);
        var after = await ReadAsync(response);

        before.Albums.Should().Equal("Resonance", "Low Season");
        after.Albums.Should().Equal("Resonance");
    }

    [Test]
    public async Task GetCollection_HidesAllEntries_ForAnotherAccount()
    {
        await RegisterAsync();
        await PutAsync("/collection/albums/Resonance");
        await PutAsync($"/collection/likes/{VideoId}");
        await CreatePlaylistAsync();
        await RegisterAsync();

        var snapshot = await Client.GetFromJsonAsync<CollectionSnapshot>("/collection");

        snapshot!.Playlists.Should().BeEmpty();
        snapshot.Likes.Should().BeEmpty();
        snapshot.Albums.Should().BeEmpty();
    }

    [Test]
    public async Task AddPlaylistTrack_RejectsAnotherListenersPlaylist_BeforeLookingUpTrack()
    {
        await RegisterAsync();
        var id = await CreatePlaylistAsync();
        await RegisterAsync();

        using var response = await Client.PutAsync($"/collection/playlists/{id}/tracks/{SearchId}", null);

        await AssertProblemAsync(response, HttpStatusCode.NotFound, "not_found");
        Resolver.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task ActivatePlaylist_UsesSavedOrder_WhenPlayingTheWholeList()
    {
        await RegisterAsync();
        var id = await CreatePlaylistAsync();
        await PutAsync($"/collection/playlists/{id}/tracks/{VideoId}");
        await PutAsync($"/collection/playlists/{id}/tracks/{MixId}");

        var queue = await StartAsync(new Target("list", ListId: id.ToString()));

        queue.Current!.Track.TrackId.Should().Be(VideoId);
        queue.Upcoming.Should().ContainSingle().Which.Track.TrackId.Should().Be(MixId);
        queue.WaveActive.Should().BeFalse();
    }

    [Test]
    public async Task PreparePlaylist_ReturnsNotFound_ForAnotherListenersPlaylist()
    {
        await RegisterAsync();
        var id = await CreatePlaylistAsync();
        await PutAsync($"/collection/playlists/{id}/tracks/{VideoId}");
        await RegisterAsync();
        var request = new PrepareRequest(new Target("list", ListId: id.ToString()));

        using var response = await Client.PostAsJsonAsync("/preparations", request);

        await AssertProblemAsync(response, HttpStatusCode.NotFound, "not_found");
        Resolver.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task PrepareLikes_RequiresConnection_WhenAllLikedTracksAreOnYandex()
    {
        var session = await RegisterAsync();
        await SaveYandexTrackAsync(session.Profile.UserId);
        var request = new PrepareRequest(new Target("list", ListId: "likes"));

        using var response = await Client.PostAsJsonAsync("/preparations", request);

        await AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity, "invalid_source");
    }

    [Test]
    public async Task ActivateLikes_SkipsDisconnectedYandex_WhenYouTubeIsAvailable()
    {
        var session = await RegisterAsync();
        await PutAsync($"/collection/likes/{VideoId}");
        await SaveYandexTrackAsync(session.Profile.UserId);

        var queue = await StartAsync(new Target("list", ListId: "likes"));

        queue.Current!.Track.TrackId.Should().Be(VideoId);
        queue.Upcoming.Should().BeEmpty();
    }

    [Test]
    public async Task ActivateLikes_StartsWithNewest_WhenPlayingLikedTracks()
    {
        await RegisterAsync();
        await PutAsync($"/collection/likes/{VideoId}");
        await PutAsync($"/collection/likes/{MixId}");

        var queue = await StartAsync(new Target("list", ListId: "likes"));

        queue.Current!.Track.TrackId.Should().Be(MixId);
        queue.Upcoming.Should().ContainSingle().Which.Track.TrackId.Should().Be(VideoId);
        queue.WaveActive.Should().BeFalse();
    }

    [Test]
    public async Task StartWave_PrefersSavedLike_WhenClientOmitsLikes()
    {
        await RegisterAsync();
        await PutAsync($"/collection/likes/{MixId}");

        var queue = await StartAsync(new Target("wave"));

        queue.Current!.Track.TrackId.Should().Be(MixId);
    }

    private async Task SaveYandexTrackAsync(Guid userId, Guid? playlistId = null)
    {
        await using var host = CreateApplication();
        using var scope = host.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        database.CollectionTracks.Add(new CollectionTrack
        {
            UserId = userId,
            PlaylistId = playlistId,
            TrackId = YandexId,
            Title = "Песня",
            Artist = "Артист",
            CoverUrl = "https://avatars.yandex.net/cover",
            Kind = TrackKinds.Music,
            DurationMs = 180_000
        });
        await database.SaveChangesAsync();
    }

    private async Task<Guid> CreatePlaylistAsync()
    {
        using var response = await Client.PostAsJsonAsync("/collection/playlists", new { name = "Дорога" });

        return (await ReadAsync(response)).Playlists.First().Id;
    }

    private async Task<CollectionSnapshot> PutAsync(string path)
    {
        using var response = await Client.PutAsync(path, null);

        return await ReadAsync(response);
    }

    private static async Task<CollectionSnapshot> ReadAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        return (await response.Content.ReadFromJsonAsync<CollectionSnapshot>())!;
    }

    private async Task<PlaybackQueue> StartAsync(Target target)
    {
        using var prepared = await Client.PostAsJsonAsync("/preparations", new PrepareRequest(target));
        prepared.StatusCode.Should().Be(HttpStatusCode.Created);
        var preparation = await prepared.Content.ReadFromJsonAsync<Preparation>();
        using var activated = await ActivateAsync(preparation!, 0);
        activated.EnsureSuccessStatusCode();

        return (await activated.Content.ReadFromJsonAsync<PlaybackQueue>())!;
    }
}
