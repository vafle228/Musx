using System.Net;
using System.Web;
using AwesomeAssertions;
using Musx.Infrastructure.Providers.Yandex;
using Musx.Infrastructure.Providers.Yandex.Exceptions;
using Musx.Infrastructure.Providers.Yandex.Models;
using Musx.Infrastructure.Tests.Fakes;
using NUnit.Framework;
using static Musx.Infrastructure.Tests.Fixtures.YandexFixture;

namespace Musx.Infrastructure.Tests.Providers.Yandex;

public class YandexMusicProviderTests
{
    [Test]
    public async Task SearchAsync_ReturnsDistinctAvailableMusic_UpToTheRequestedLimit()
    {
        // Arrange
        const string query = "Север &type=album";
        var handler = new YandexHttpHandler(Search(Track("4", available: false), Track("5", type: "podcast-episode"),
            Track("1:2"), Track(33221455), Track(Id), Track("6"), Track("7")));
        using var client = new HttpClient(handler);
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        // Act
        var tracks = await provider.SearchAsync(query, 2, CancellationToken.None);

        // Assert
        tracks.Select(track => track.Id).Should().Equal(Id, "6");
        (tracks[0] with { Details = null }).Should().Be(
            new YandexTrack(Id, "Север (Live)", "Первый, Второй", TimeSpan.FromMilliseconds(212345), CoverUrl));
        tracks[0].Details!.Version.Should().Be("Live");
        tracks[0].Details!.Artists.Select(artist => artist.Name).Should().Equal("Первый", "Второй");
        var parameters = HttpUtility.ParseQueryString(handler.Requests.Single().RequestUri!.Query);
        parameters["text"].Should().Be(query);
        parameters["type"].Should().Be("track");
    }

    [Test]
    public async Task SimilarAsync_ReturnsAvailableMusic_ForTheRequestedSeed()
    {
        var handler = new YandexHttpHandler(Similar(Track("5", available: false), Track("7"), Track("8")));
        using var client = new HttpClient(handler);
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        var tracks = await provider.SimilarAsync(Id, 1, CancellationToken.None);

        tracks.Single().Id.Should().Be("7");
        handler.Requests.Single().RequestUri!.AbsolutePath.Should().Be($"/tracks/{Id}/similar");
    }

    [TestCase("https://avatars.yandex.net.example.org/%%")]
    [TestCase("https://account@avatars.yandex.net/%%")]
    [TestCase("http://avatars.yandex.net/%%")]
    [TestCase("https://avatars.yandex.net:8443/%%")]
    public async Task GetAsync_OmitsCover_WhenUrlIsNotTrusted(string cover)
    {
        // Arrange
        using var client = new HttpClient(new YandexHttpHandler(Tracks(Track(Id, cover: cover))));
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        // Act
        var track = await provider.GetAsync(Id, CancellationToken.None);

        // Assert
        track.CoverUrl.Should().BeNull();
    }

    [TestCase(HttpStatusCode.Unauthorized, true)]
    [TestCase(HttpStatusCode.Forbidden, false)]
    [TestCase(HttpStatusCode.NotFound, false)]
    public async Task SearchAsync_IdentifiesRejectedToken_WhenSearchFails(HttpStatusCode status, bool unauthorized)
    {
        // Arrange
        using var client = new HttpClient(new YandexHttpHandler(new HttpResponseMessage(status)));
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        // Act
        var search = () => provider.SearchAsync("Север", 1, CancellationToken.None);

        // Assert
        var error = await search.Should().ThrowAsync<YandexMusicException>();
        error.Which.Unavailable.Should().BeFalse();
        error.Which.Unauthorized.Should().Be(unauthorized);
    }

    [Test]
    public async Task ResolveAsync_SkipsFileLookup_WhenTheTrackIsUnavailable()
    {
        // Arrange
        var handler = new YandexHttpHandler(Tracks(Track(Id, available: false)));
        using var client = new HttpClient(handler);
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        // Act
        var resolve = () => provider.ResolveAsync(Id, CancellationToken.None);

        // Assert
        var error = await resolve.Should().ThrowAsync<YandexMusicException>();
        error.Which.Unavailable.Should().BeTrue();
        handler.Requests.Should().ContainSingle();
    }

    [TestCase("")]
    [TestCase("1234567890123456")]
    [TestCase("123:456")]
    [TestCase("1٢")]
    [TestCase("123/456")]
    public async Task ResolveAsync_RejectsInvalidId_BeforeRequestingMetadata(string id)
    {
        // Arrange
        var handler = new YandexHttpHandler();
        using var client = new HttpClient(handler);
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        // Act
        var resolve = () => provider.ResolveAsync(id, CancellationToken.None);

        // Assert
        await resolve.Should().ThrowAsync<YandexMusicException>();
        handler.Requests.Should().BeEmpty();
    }

    [Test]
    public async Task ResolveAsync_ProbesTheSignedFile_WithoutSendingOAuthToCdn()
    {
        // Arrange
        var handler = new YandexHttpHandler(Tracks(Track(Id)), FileInfo(), Probe());
        using var client = new HttpClient(handler);
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        // Act
        var audio = await provider.ResolveAsync(Id, CancellationToken.None);

        // Assert
        audio.ContentType.Should().Be("audio/mpeg");
        audio.SizeBytes.Should().Be(4200000);
        audio.Url.Should().Be(new Uri(Url));
        audio.CoverUrl.Should().Be(CoverUrl);
        handler.Requests.Should().HaveCount(3);
        handler.Requests.Take(2).Should().OnlyContain(request => request.RequestUri!.Host == "api.music.yandex.net"
            && request.Headers.Authorization!.ToString() == "OAuth " + Token);
        var probe = handler.Requests.Last();
        probe.RequestUri.Should().Be(audio.Url);
        probe.Headers.Authorization.Should().BeNull();
        probe.Headers.Range!.ToString().Should().Be("bytes=0-0");
        probe.Headers.UserAgent.ToString().Should().Be(audio.UserAgent);
    }

    [Test]
    public async Task ResolveAsync_SkipsCdn_WhenOnlyPreviewIsAvailable()
    {
        // Arrange
        var handler = new YandexHttpHandler(Tracks(Track(Id)), FileInfo(quality: "preview"));
        using var client = new HttpClient(handler);
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        // Act
        var resolve = () => provider.ResolveAsync(Id, CancellationToken.None);

        // Assert
        var error = await resolve.Should().ThrowAsync<YandexMusicException>();
        error.Which.Unavailable.Should().BeTrue();
        handler.Requests.Should().HaveCount(2);
    }

    [TestCase("http://s1.strm.yandex.net/test")]
    [TestCase("https://x.storage.yandex.net.example.org/test")]
    [TestCase("https://evilstrm.yandex.net/test")]
    [TestCase("https://x.strm.yandex.net:8080/test")]
    [TestCase("https://user@x.strm.yandex.net/test")]
    [TestCase(Url, "999")]
    [TestCase(Url, Id, "flac")]
    [TestCase(Url, Id, "mp3", "encraw")]
    [TestCase(Url, Id, "mp3", "raw", "key")]
    public async Task ResolveAsync_StopsBeforeCdn_WhenRenditionIsUnsafeOrMismatched(
        string url, string id = Id, string codec = "mp3", string transport = "raw", string? key = null)
    {
        // Arrange
        var file = FileInfo(url, id, codec: codec, transport: transport, key: key);
        var handler = new YandexHttpHandler(Tracks(Track(Id)), file);
        using var client = new HttpClient(handler);
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        // Act
        var resolve = () => provider.ResolveAsync(Id, CancellationToken.None);

        // Assert
        var error = await resolve.Should().ThrowAsync<YandexMusicException>();
        error.Which.Unavailable.Should().BeFalse();
        handler.Requests.Should().HaveCount(2);
    }

    [TestCase(HttpStatusCode.Unauthorized, "bytes 0-0/4200000", 1)]
    [TestCase(HttpStatusCode.OK, "bytes 0-0/4200000", 1)]
    [TestCase(HttpStatusCode.PartialContent, "bytes 0-0/*", 1)]
    [TestCase(HttpStatusCode.PartialContent, "bytes 1-1/4200000", 1)]
    [TestCase(HttpStatusCode.PartialContent, "bytes 0-0/4200000", 2)]
    public async Task ResolveAsync_RejectsUnexpectedRange_WhenProbingCdn(HttpStatusCode status, string range, int length)
    {
        // Arrange
        using var client = new HttpClient(new YandexHttpHandler(Tracks(Track(Id)), FileInfo(), Probe(status, range, length)));
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        // Act
        var resolve = () => provider.ResolveAsync(Id, CancellationToken.None);

        // Assert
        var error = await resolve.Should().ThrowAsync<YandexMusicException>();
        error.Which.Unavailable.Should().BeFalse();
        error.Which.Unauthorized.Should().BeFalse();
    }

    [TestCase(HttpStatusCode.Unauthorized, false, true)]
    [TestCase(HttpStatusCode.Forbidden, false, false)]
    [TestCase(HttpStatusCode.TooManyRequests, false, false)]
    [TestCase(HttpStatusCode.ServiceUnavailable, false, false)]
    [TestCase(HttpStatusCode.NotFound, true, false)]
    public async Task GetAsync_ClassifiesFailure_WhenApiRejectsRequest(
        HttpStatusCode status, bool unavailable, bool unauthorized)
    {
        // Arrange
        var failure = new HttpResponseMessage(status) { Content = new StringContent(Token) };
        using var client = new HttpClient(new YandexHttpHandler(failure));
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);

        // Act
        var get = () => provider.GetAsync(Id, CancellationToken.None);

        // Assert
        var error = await get.Should().ThrowAsync<YandexMusicException>();
        error.Which.Unavailable.Should().Be(unavailable);
        error.Which.Unauthorized.Should().Be(unauthorized);
        error.Which.Message.Should().NotContain(Token);
        error.Which.InnerException.Should().NotBeNull();
    }

    [Test]
    public async Task ResolveAsync_PropagatesCancellation_BeforeSendingRequest()
    {
        // Arrange
        var handler = new YandexHttpHandler();
        using var client = new HttpClient(handler);
        var provider = new YandexMusicProvider(client, Token, TimeProvider.System);
        var cancellation = new CancellationToken(canceled: true);

        // Act
        var resolve = () => provider.ResolveAsync(Id, cancellation);

        // Assert
        var error = await resolve.Should().ThrowAsync<OperationCanceledException>();
        error.Which.CancellationToken.Should().Be(cancellation);
        handler.Requests.Should().BeEmpty();
    }

    [Test]
    public void Constructor_ReportsInvalidTokenAsSetupFailure_BeforeSendingRequest()
    {
        // Arrange
        using var client = new HttpClient();

        // Act
        var create = () => new YandexMusicProvider(client, "invalid token", TimeProvider.System);

        // Assert
        create.Should().Throw<YandexMusicException>().Which.Unauthorized.Should().BeFalse();
    }

    [Test]
    public void Constructor_RejectsDifferentApiOrigin_BeforeSendingToken()
    {
        // Arrange
        using var client = new HttpClient { BaseAddress = new Uri("https://api.music.yandex.net.example.org") };

        // Act
        var create = () => new YandexMusicProvider(client, Token, TimeProvider.System);

        // Assert
        create.Should().Throw<YandexMusicException>();
    }
}
