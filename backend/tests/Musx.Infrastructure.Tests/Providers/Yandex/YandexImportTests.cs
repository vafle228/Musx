using System.Net;
using AwesomeAssertions;
using Musx.Infrastructure.Providers.Yandex;
using Musx.Infrastructure.Providers.Yandex.Exceptions;
using Musx.Infrastructure.Tests.Fakes;
using NUnit.Framework;
using static Musx.Infrastructure.Tests.Fixtures.YandexFixture;

namespace Musx.Infrastructure.Tests.Providers.Yandex;

public sealed class YandexImportTests
{
    [Test]
    public async Task ImportAsync_ResolvesLikesInSourceOrder_WithoutDuplicatesOrUnrequestedTracks()
    {
        var handler = new YandexHttpHandler(Account(), Likes("4", "5", "6", "4", "7", "1/2", "8"),
            Tracks(Track("8"), Track("5", available: false), Track("6", type: "podcast-episode"), Track("4"), Track("9")));
        using var client = new HttpClient(handler);
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        var page = await provider.ImportAsync("likes", CancellationToken.None);

        page.Items.Select(item => item.Id).Should().Equal("4", "8");
        page.Items.Select(item => item.Tracks.Single().Id).Should().Equal("4", "8");
        page.Unavailable.Should().Be(4);
        handler.Requests.Select(request => request.RequestUri!.AbsolutePath)
            .Should().Equal("/account/status", "/users/42/likes/tracks", "/tracks");
        handler.Requests.Should().OnlyContain(request => request.RequestUri!.Host == "api.music.yandex.net"
            && request.Headers.Authorization!.ToString() == "OAuth " + Token);
    }

    [Test]
    public async Task ImportAsync_ReportsMissingBatch_AndContinuesWithRemainingLikes()
    {
        var likes = Enumerable.Range(1, 101).Select(id => id.ToString()).ToArray();
        var handler = new YandexHttpHandler(Account(), Likes(likes),
            new HttpResponseMessage(HttpStatusCode.Forbidden), Tracks(Track("101")));
        using var client = new HttpClient(handler);
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        var page = await provider.ImportAsync("likes", CancellationToken.None);

        page.Items.Single().Id.Should().Be("101");
        page.Unavailable.Should().Be(100);
    }

    [Test]
    public async Task ImportAsync_ReportsRemainingAlbumsWithoutRequests_WhenRateLimited()
    {
        var albums = Result(new[] { new { id = 1 }, new { id = 2 }, new { id = 3 } });
        var first = Result(new { id = 1, title = "Лёд", volumes = new[] { new[] { Track("9") } } });
        var handler = new YandexHttpHandler(Account(), albums, first, new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        using var client = new HttpClient(handler);
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        var page = await provider.ImportAsync("albums", CancellationToken.None);

        page.Items.Single().Id.Should().Be("1");
        page.Unavailable.Should().Be(2);
        page.RateLimited.Should().BeTrue();
        handler.Requests.Should().HaveCount(4);
    }

    [TestCase("likes")]
    [TestCase("playlists")]
    public async Task ImportAsync_ReportsRateLimit_WhenTheFirstListIsBlocked(string category)
    {
        var handler = new YandexHttpHandler(Account(), new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        using var client = new HttpClient(handler);
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        var import = () => provider.ImportAsync(category, CancellationToken.None);

        var error = await import.Should().ThrowAsync<YandexMusicException>();
        error.Which.RateLimited.Should().BeTrue();
        handler.Requests.Should().HaveCount(2);
    }

    [Test]
    public async Task ImportAsync_ReturnsEmptyPage_WhenThereAreNoLikes()
    {
        using var client = new HttpClient(new YandexHttpHandler(Account(), Likes()));
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        var page = await provider.ImportAsync("likes", CancellationToken.None);

        page.Items.Should().BeEmpty();
        page.Unavailable.Should().Be(0);
    }

    [Test]
    public async Task ImportAsync_SkipsOnlyInvalidTracks_WhenMetadataContainsNullCharacters()
    {
        var tracks = Tracks(Track("1", title: "Се\0вер"), Track("2", version: "Li\0ve"),
            Track("3", artist: "Гру\0ппа"), Track("4", cover: Cover + "\0"));
        using var client = new HttpClient(new YandexHttpHandler(Account(), Likes("1", "2", "3", "4"), tracks));
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        var page = await provider.ImportAsync("likes", CancellationToken.None);

        var track = page.Items.Single().Tracks.Single();
        track.Id.Should().Be("4");
        track.CoverUrl.Should().BeNull();
        page.Unavailable.Should().Be(3);
    }

    [Test]
    public async Task ImportAsync_RejectsLikes_WhenAccountDoesNotMatch()
    {
        var library = Result(new { library = new { uid = 21, tracks = new[] { new { id = "9" } } } });
        var handler = new YandexHttpHandler(Account(), library);
        using var client = new HttpClient(handler);
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        var import = () => provider.ImportAsync("likes", CancellationToken.None);

        await import.Should().ThrowAsync<YandexMusicException>();
        handler.Requests.Should().HaveCount(2);
    }

    [Test]
    public async Task ImportAsync_RejectsMissingTracks_WhenLibraryHasNoList()
    {
        var library = Result(new { library = new { uid = 42 } });
        using var client = new HttpClient(new YandexHttpHandler(Account(), library));
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        var import = () => provider.ImportAsync("likes", CancellationToken.None);

        await import.Should().ThrowAsync<YandexMusicException>();
    }

    [Test]
    public async Task ImportAsync_PreservesAlbumOrderAcrossDiscs_AndCountsIncompleteResponses()
    {
        var saved = Result(new[] { new { id = 123 }, new { id = 123 }, new { id = 456 } });
        var album = Result(new
        {
            id = 123, title = "Два диска", trackCount = 3, pager = new { total = 4 },
            volumes = new[] { new[] { Track("6"), Track("7", available: false) }, new[] { Track("5") } }
        });
        var handler = new YandexHttpHandler(Account(), saved, album, new HttpResponseMessage(HttpStatusCode.NotFound));
        using var client = new HttpClient(handler);
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        var page = await provider.ImportAsync("albums", CancellationToken.None);

        var item = page.Items.Single();
        item.Id.Should().Be("123");
        item.Name.Should().Be("Два диска");
        item.Tracks.Select(track => track.Id).Should().Equal("6", "5");
        page.Unavailable.Should().Be(3);
        handler.Requests.Select(request => request.RequestUri!.AbsolutePath)
            .Should().Equal("/account/status", "/users/42/likes/albums", "/albums/123/with-tracks", "/albums/456/with-tracks");
    }

    [Test]
    public async Task ImportAsync_KeepsOtherAlbums_WhenOneTitleContainsANullCharacter()
    {
        var saved = Result(new[] { new { id = 1 }, new { id = 2 } });
        var invalid = Result(new { id = 1, title = "Ле\0то", volumes = new[] { new[] { Track("5") } } });
        var valid = Result(new { id = 2, title = "Зима", volumes = new[] { new[] { Track("6") } } });
        using var client = new HttpClient(new YandexHttpHandler(Account(), saved, invalid, valid));
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        var page = await provider.ImportAsync("albums", CancellationToken.None);

        page.Items.Single().Id.Should().Be("2");
        page.Unavailable.Should().Be(1);
    }

    [Test]
    public async Task ImportAsync_CombinesOwnedAndLikedPlaylists_WithDistinctOwnersAndEmbeddedTracks()
    {
        var own = new { uid = 42, kind = 1000 };
        var saved = new { uid = 43, kind = 1000 };
        var liked = Result(new[] { new { playlist = own }, new { playlist = saved } });
        var first = Result(new { uid = 42, kind = 1000, title = "День", tracks = new[] { new { track = Track("6") } } });
        var second = Result(new
        {
            owner = new { uid = 43 }, kind = 1000, title = "Ночь", trackCount = 4,
            tracks = new[] { new { id = "5" }, new { id = "6" }, new { id = "5" } }
        });
        var handler = new YandexHttpHandler(Account(), Result(new[] { own }), liked, first, second, Tracks(Track("5")));
        using var client = new HttpClient(handler);
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        var page = await provider.ImportAsync("playlists", CancellationToken.None);

        page.Items.Select(item => item.Id).Should().Equal("42:1000", "43:1000");
        page.Items.Select(item => item.Name).Should().Equal("День", "Ночь");
        page.Items.Last().Tracks.Select(track => track.Id).Should().Equal("5", "6");
        page.Unavailable.Should().Be(1);
        handler.Requests.Select(request => request.RequestUri!.AbsolutePath).Should().Equal(
            "/account/status", "/users/42/playlists/list", "/users/42/likes/playlists",
            "/users/42/playlists/1000", "/users/43/playlists/1000", "/tracks");
    }

    [Test]
    public async Task ImportAsync_PreservesSavedPlaylists_WhenOwnPlaylistsAreUnavailable()
    {
        var saved = Result(new[] { new { id = "43:1000" } });
        var playlist = Result(new { uid = 43, kind = 1000, title = "Микс", tracks = new[] { new { track = Track("9") } } });
        using var client = new HttpClient(new YandexHttpHandler(Account(), new HttpResponseMessage(HttpStatusCode.Forbidden),
            saved, playlist));
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        var page = await provider.ImportAsync("playlists", CancellationToken.None);

        page.Items.Single().Id.Should().Be("43:1000");
        page.Unavailable.Should().Be(1);
    }

    [Test]
    public async Task ImportAsync_RejectsCategory_WhenBothPlaylistListsAreMissing()
    {
        var handler = new YandexHttpHandler(Account(), new HttpResponseMessage(HttpStatusCode.Forbidden),
            new HttpResponseMessage(HttpStatusCode.Forbidden));
        using var client = new HttpClient(handler);
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        var import = () => provider.ImportAsync("playlists", CancellationToken.None);

        await import.Should().ThrowAsync<YandexMusicException>();
    }

    [Test]
    public async Task ImportAsync_ImportsEmptyPlaylist_WhenAnotherPlaylistOmitsItsContents()
    {
        var own = Result(new[] { new { uid = 42, kind = 101 }, new { uid = 42, kind = 102 } });
        var saved = Result(Array.Empty<object>());
        var empty = Result(new { uid = 42, kind = 101, title = "Пустой", tracks = Array.Empty<object>() });
        var missing = Result(new { uid = 42, kind = 102, title = "Нет ответа" });
        using var client = new HttpClient(new YandexHttpHandler(Account(), own, saved, empty, missing));
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        var page = await provider.ImportAsync("playlists", CancellationToken.None);

        page.Items.Single().Id.Should().Be("42:101");
        page.Items.Single().Tracks.Should().BeEmpty();
        page.Unavailable.Should().Be(1);
    }

    [Test]
    public async Task ImportAsync_SkipsPlaylistBeforeLoadingTracks_WhenTitleContainsAControlCharacter()
    {
        var own = Result(new[] { new { uid = 42, kind = 101 }, new { uid = 42, kind = 102 } });
        var saved = Result(Array.Empty<object>());
        var invalid = Result(new { uid = 42, kind = 101, title = "Моя\nмузыка", tracks = new[] { new { id = "1" } } });
        var valid = Result(new { uid = 42, kind = 102, title = " Музыка ", tracks = Array.Empty<object>() });
        var handler = new YandexHttpHandler(Account(), own, saved, invalid, valid);
        using var client = new HttpClient(handler);
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        var page = await provider.ImportAsync("playlists", CancellationToken.None);

        page.Items.Single().Name.Should().Be("Музыка");
        page.Unavailable.Should().Be(1);
        handler.Requests.Should().NotContain(request => request.RequestUri!.AbsolutePath == "/tracks");
    }

    [Test]
    public async Task ImportAsync_RecordsOnePlayPerTrackAndDay_WithoutInventingListeningTime()
    {
        var tabs = new[]
        {
            HistoryDay("2026-11-02", Enumerable.Repeat("1", 15).ToArray()),
            HistoryDay("03.11.2026", "1"),
            HistoryDay("2026-11-04T00:00:00+03:00", "1"),
            HistoryDay("?", "2", "2", "3")
        };
        var handler = new YandexHttpHandler(Result(new { history_tabs = tabs }), Tracks(Track("1"), Track("2")));
        using var client = new HttpClient(handler);
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        var page = await provider.ImportAsync("history", CancellationToken.None);

        page.Items.Select(item => item.Id).Should().BeEquivalentTo("2026-11-02:1", "2026-11-03:1", "2026-11-04:1", "undated:2");
        page.Items.Should().OnlyContain(item => item.ListenedMs == null);
        page.Items.Single(item => item.Id == "undated:2").StartedAt.Should().BeNull();
        page.Items.Single(item => item.Id == "2026-11-04:1").StartedAt.Should()
            .Be(new DateTimeOffset(2026, 11, 4, 0, 0, 0, TimeSpan.Zero));
        page.Unavailable.Should().Be(1);
        handler.Requests.Should().HaveCount(2);
    }

    [Test]
    public async Task ImportAsync_UsesEmbeddedHistory_WithoutLookingUpOtherTypesAsTracks()
    {
        var song = new { type = "track", data = new { full_model = new { track = Track("2") } } };
        var artist = new { type = "artist", data = new { item_id = new { id = "4" } } };
        var group = new { tracks = new object[] { song, artist } };
        var tab = new { date = "20261104", items = new[] { group } };
        var handler = new YandexHttpHandler(Result(new { history_tabs = new[] { tab } }));
        using var client = new HttpClient(handler);
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        var page = await provider.ImportAsync("history", CancellationToken.None);

        page.Items.Single().Id.Should().Be("2026-11-04:2");
        page.Unavailable.Should().Be(1);
        handler.Requests.Should().ContainSingle();
    }

    [TestCase("{}")]
    [TestCase("{\"result\":{}}")]
    [TestCase("invalid json")]
    public async Task ImportAsync_RejectsMissingHistory_InsteadOfReturningEmptyList(string body)
    {
        using var client = new HttpClient(new YandexHttpHandler(new HttpResponseMessage { Content = new StringContent(body) }));
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        var import = () => provider.ImportAsync("history", CancellationToken.None);

        await import.Should().ThrowAsync<YandexMusicException>();
    }

    [Test]
    public async Task ImportAsync_RejectsMissingAlbums_InsteadOfReturningEmptyList()
    {
        var failure = new HttpResponseMessage { Content = new StringContent("{}") };
        using var client = new HttpClient(new YandexHttpHandler(Account(), failure));
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        var import = () => provider.ImportAsync("albums", CancellationToken.None);

        await import.Should().ThrowAsync<YandexMusicException>();
    }

    [Test]
    public async Task ImportAsync_ReturnsEmptyPage_WhenSavedAlbumArrayIsEmpty()
    {
        using var client = new HttpClient(new YandexHttpHandler(Account(), Result(Array.Empty<object>())));
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        var page = await provider.ImportAsync("albums", CancellationToken.None);

        page.Items.Should().BeEmpty();
        page.Unavailable.Should().Be(0);
    }

    [TestCase(HttpStatusCode.Unauthorized, true)]
    [TestCase(HttpStatusCode.Forbidden, false)]
    public async Task ImportAsync_RejectsInaccessibleCategory_WhenLibraryRequestFails(HttpStatusCode status, bool unauthorized)
    {
        var failure = new HttpResponseMessage(status) { Content = new StringContent(Token) };
        using var client = new HttpClient(new YandexHttpHandler(Account(), failure));
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        var import = () => provider.ImportAsync("likes", CancellationToken.None);

        var error = await import.Should().ThrowAsync<YandexMusicException>();
        error.Which.Unauthorized.Should().Be(unauthorized);
        error.Which.Message.Should().NotContain(Token);
    }

    [Test]
    public async Task ImportAsync_PropagatesRejectedToken_WhenReadingAlbumTracks()
    {
        var albums = Result(new[] { new { id = 123 } });
        var failure = new HttpResponseMessage(HttpStatusCode.Unauthorized);
        using var client = new HttpClient(new YandexHttpHandler(Account(), albums, failure));
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        var import = () => provider.ImportAsync("albums", CancellationToken.None);

        var error = await import.Should().ThrowAsync<YandexMusicException>();
        error.Which.Unauthorized.Should().BeTrue();
    }

    [Test]
    public async Task ImportAsync_PropagatesCancellation_BeforeContactingThePlatform()
    {
        var handler = new YandexHttpHandler();
        using var client = new HttpClient(handler);
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        var import = () => provider.ImportAsync("history", new CancellationToken(canceled: true));

        await import.Should().ThrowAsync<OperationCanceledException>();
        handler.Requests.Should().BeEmpty();
    }

    [Test]
    public async Task ImportAsync_StopsLoadingTracks_WhenCancelledDuringBatch()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new YandexHttpHandler(Account(), Likes("1"))
        {
            OnRequest = request =>
            {
                if (request.RequestUri!.AbsolutePath == "/tracks")
                    cancellation.Cancel();
            }
        };
        using var client = new HttpClient(handler);
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        var import = () => provider.ImportAsync("likes", cancellation.Token);

        await import.Should().ThrowAsync<OperationCanceledException>();
        handler.Requests.Should().HaveCount(3);
    }
}
