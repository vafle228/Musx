using System.Net;
using System.Net.Http.Headers;
using AwesomeAssertions;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Tests.Fixtures;
using NUnit.Framework;
using static Musx.Api.IntegrationTests.Fakes.FakeCdnHandler;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class MediaControllerTests : PlaybackFixture
{
    [TestCase(null, 512)]
    [TestCase(160, 160)]
    [TestCase(256, 256)]
    [TestCase(512, 512)]
    [TestCase(8192, 512)]
    public async Task GetMedia_ContinuesAfterActivation_WhenPreloadingAnOpenRange(int? requestedKiB, int expectedKiB)
    {
        var prefixSize = expectedKiB * 1024;
        var ready = await PrepareAsync();
        var suffix = requestedKiB.HasValue ? $"&prefixKiB={requestedKiB}" : "";
        using var request = new HttpRequestMessage(HttpMethod.Get, ready.Media.Url + "&preload=true" + suffix);
        request.Headers.Range = new RangeHeaderValue(0, null);

        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        await using var stream = await response.Content.ReadAsStreamAsync();
        var bytes = new byte[SongSize];
        await stream.ReadExactlyAsync(bytes.AsMemory(0, prefixSize));
        var rest = stream.ReadExactlyAsync(bytes.AsMemory(prefixSize)).AsTask();

        response.StatusCode.Should().Be(HttpStatusCode.PartialContent);
        response.Content.Headers.ContentLength.Should().Be(SongSize);
        Cdn.RequestCount.Should().Be(1);
        rest.IsCompleted.Should().BeFalse();

        using var activation = await ActivateAsync(ready, 0);
        activation.EnsureSuccessStatusCode();
        await rest.WaitAsync(TimeSpan.FromSeconds(5));
        Cdn.RequestCount.Should().Be(2);
        bytes[prefixSize - 1].Should().Be(255);
        bytes[prefixSize].Should().Be(0);
        bytes[^1].Should().Be((byte)((SongSize - 1) % 256));
    }

    [Test]
    public async Task GetMedia_StopsWaitingWithoutReadingCdn_WhenPreloadIsCancelled()
    {
        var ready = await PrepareAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, ready.Media.Url + "&preload=true");
        request.Headers.Range = new RangeHeaderValue(600_000, null);
        var waiting = Client.SendAsync(request);

        using var cancelled = await Client.DeleteAsync($"/preparations/{ready.PreparationId}");
        using var response = await waiting.WaitAsync(TimeSpan.FromSeconds(5));

        cancelled.StatusCode.Should().Be(HttpStatusCode.NoContent);
        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "invalid_ticket");
        Cdn.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task HeadMedia_ReturnsMetadataWithoutReadingCdn_ForValidTicket()
    {
        // Arrange
        var ready = await PrepareAsync();
        using var request = new HttpRequestMessage(HttpMethod.Head, ready.Media.Url);

        // Act
        using var response = await Client.SendAsync(request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentLength.Should().Be(SongSize);
        response.Content.Headers.ContentType!.MediaType.Should().Be("audio/mp4");
        (await response.Content.ReadAsByteArrayAsync()).Should().BeEmpty();
        Cdn.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task HeadMedia_ReturnsPartialHeaders_ForValidRange()
    {
        // Arrange
        var ready = await PrepareAsync();
        using var request = new HttpRequestMessage(HttpMethod.Head, ready.Media.Url);
        request.Headers.Range = new RangeHeaderValue(5, 9);

        // Act
        using var response = await Client.SendAsync(request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.PartialContent);
        response.Content.Headers.ContentLength.Should().Be(5);
        response.Content.Headers.ContentRange!.ToString().Should().Be($"bytes 5-9/{SongSize}");
        (await response.Content.ReadAsByteArrayAsync()).Should().BeEmpty();
        Cdn.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task HeadMedia_ReturnsFileSizeWithoutBody_ForInvalidRange()
    {
        // Arrange
        var ready = await PrepareAsync();
        using var request = new HttpRequestMessage(HttpMethod.Head, ready.Media.Url);
        request.Headers.Range = new RangeHeaderValue(SongSize, null);

        // Act
        using var response = await Client.SendAsync(request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.RequestedRangeNotSatisfiable);
        response.Content.Headers.ContentRange!.ToString().Should().Be($"bytes */{SongSize}");
        (await response.Content.ReadAsByteArrayAsync()).Should().BeEmpty();
        Cdn.RequestCount.Should().Be(0);
    }

    [TestCase("bytes=0-1", 0, 1)]
    [TestCase("bytes=100000-100099", 100000, 100099)]
    [TestCase("bytes=2097182-", SongSize - 3, SongSize - 1)]
    [TestCase("bytes=2097182-99999999", SongSize - 3, SongSize - 1)]
    [TestCase("bytes=-10", SongSize - 10, SongSize - 1)]
    public async Task GetMedia_ReturnsExactRange_WithTicketOnly(string range, int first, int last)
    {
        // Arrange
        var ready = await PrepareAsync();
        Client.DefaultRequestHeaders.Authorization = null;
        Client.DefaultRequestHeaders.Range = RangeHeaderValue.Parse(range);

        // Act
        using var response = await Client.GetAsync(ready.Media.Url);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.PartialContent);
        response.Headers.AcceptRanges.Should().Contain("bytes");
        response.Content.Headers.ContentRange!.ToString().Should().Be($"bytes {first}-{last}/{SongSize}");
        response.Content.Headers.ContentLength.Should().Be(last - first + 1);
        response.Content.Headers.ContentType!.MediaType.Should().Be("audio/mp4");
        var bytes = await response.Content.ReadAsByteArrayAsync();
        bytes.Should().HaveCount(last - first + 1);
        bytes[0].Should().Be((byte)first);
        bytes[^1].Should().Be((byte)last);
        Cdn.RequestCount.Should().Be(1);
    }

    [Test]
    public async Task GetMedia_ReturnsAllChunks_WithoutRangeOrSession()
    {
        // Arrange
        var ready = await PrepareAsync();
        Client.DefaultRequestHeaders.Authorization = null;

        // Act
        using var response = await Client.GetAsync(ready.Media.Url);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.AcceptRanges.Should().Contain("bytes");
        response.Content.Headers.ContentRange.Should().BeNull();
        response.Content.Headers.ContentLength.Should().Be(SongSize);
        response.Content.Headers.ContentType!.MediaType.Should().Be("audio/mp4");
        var bytes = await response.Content.ReadAsByteArrayAsync();
        bytes.Should().HaveCount(SongSize);
        bytes[0].Should().Be(0);
        bytes[^1].Should().Be((byte)(Cdn.SizeBytes - 1));
        Cdn.RequestCount.Should().Be(2);
    }

    [TestCase("bytes=0-1,3-4")]
    [TestCase("bytes=-0")]
    [TestCase("bytes=9000000-")]
    [TestCase("x=5-9")]
    public async Task GetMedia_ReturnsFileSizeWithoutReadingCdn_ForInvalidRange(string range)
    {
        // Arrange
        var ready = await PrepareAsync();
        Client.DefaultRequestHeaders.TryAddWithoutValidation("Range", range);

        // Act
        using var response = await Client.GetAsync(ready.Media.Url);

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.RequestedRangeNotSatisfiable, "invalid_range");
        response.Content.Headers.ContentRange!.ToString().Should().Be($"bytes */{SongSize}");
        Cdn.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task GetMedia_ReturnsIndexWithoutRereadingCdn_ForSuffixInsideIndex()
    {
        // Arrange
        Cdn.LongMix = true;
        var ready = await PrepareAsync();
        var index = Mp4Fixture.ExpectedSeekIndex(wide: false);
        Client.DefaultRequestHeaders.Range = new RangeHeaderValue(null, 16);

        // Act
        var bytes = await Client.GetByteArrayAsync(ready.Media.Url);

        // Assert
        ready.Media.SizeBytes.Should().Be(Cdn.SizeBytes + index.Length);
        bytes.Should().Equal(index[^16..]);
        Cdn.RequestCount.Should().Be(1);
    }

    [Test]
    public async Task GetMedia_JoinsAudioAndIndex_WhenRangeCrossesBoundary()
    {
        // Arrange
        Cdn.LongMix = true;
        var ready = await PrepareAsync();
        var index = Mp4Fixture.ExpectedSeekIndex(wide: false);
        Client.DefaultRequestHeaders.Range = new RangeHeaderValue(Cdn.SizeBytes - 1, Cdn.SizeBytes + 7);

        // Act
        var bytes = await Client.GetByteArrayAsync(ready.Media.Url);

        // Assert
        bytes[0].Should().Be((byte)(Cdn.SizeBytes - 1));
        bytes[1..].Should().Equal(index[..8]);
        Cdn.RequestCount.Should().Be(2);
        Cdn.ReceivedAuthorization.Should().BeFalse();
    }

    [Test]
    public async Task GetMedia_ReturnsUnauthorized_WhenTicketIsMissing()
    {
        // Arrange
        var ready = await PrepareAsync();
        var path = new Uri(ready.Media.Url).AbsolutePath;

        // Act
        using var response = await Client.GetAsync(path);

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "invalid_ticket");
        Cdn.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task GetMedia_ReturnsUnauthorized_WhenTicketIsIncorrect()
    {
        // Arrange
        var ready = await PrepareAsync();

        // Act
        using var response = await Client.GetAsync(ready.Media.Url + "bad");

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "invalid_ticket");
        Cdn.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task GetMedia_ReturnsUnauthorized_WhenPreparationExpiresBeforeActivation()
    {
        // Arrange
        var ready = await PrepareAsync();
        Clock.Now = ready.ExpiresAt;

        // Act
        using var response = await Client.GetAsync(ready.Media.Url);

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "invalid_ticket");
        Cdn.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task GetMedia_KeepsActiveTicket_WhenPreparationExpiresAfterActivation()
    {
        // Arrange
        var active = await PrepareAndActivateAsync();
        Clock.Now = active.ExpiresAt;
        Client.DefaultRequestHeaders.Authorization = null;
        Client.DefaultRequestHeaders.Range = new RangeHeaderValue(0, 1);

        // Act
        using var response = await Client.GetAsync(active.Media.Url);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.PartialContent);
    }

    [Test]
    public async Task GetMedia_ReturnsUnauthorized_WhenActiveTicketExpires()
    {
        // Arrange
        var active = await PrepareAndActivateAsync();
        Clock.Now = active.Media.ExpiresAt;

        // Act
        using var response = await Client.GetAsync(active.Media.Url);

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "invalid_ticket");
        Cdn.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task GetMedia_ReturnsServiceUnavailable_WhenCdnClosesStreamBeforeFirstByte()
    {
        // Arrange
        var ready = await PrepareAsync();
        Cdn.TruncateOnRequest = 1;
        Client.DefaultRequestHeaders.Range = new RangeHeaderValue(0, 1);

        // Act
        using var response = await Client.GetAsync(ready.Media.Url);

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "media_unavailable");
        response.Content.Headers.ContentRange.Should().BeNull();
        Cdn.RequestCount.Should().Be(1);
    }

    [Test]
    public async Task GetMedia_AbortsTransfer_WhenSecondChunkIsTruncated()
    {
        // Arrange
        var ready = await PrepareAsync();
        Cdn.TruncateOnRequest = 2;

        // Act
        var read = () => Client.GetByteArrayAsync(ready.Media.Url);

        // Assert
        var failure = await read.Should().ThrowAsync<HttpRequestException>();
        failure.Which.InnerException.Should().BeOfType<IOException>();
        Cdn.RequestCount.Should().Be(2);
    }

    [Test]
    public async Task GetMedia_ReturnsServiceUnavailable_WhenCdnIgnoresRange()
    {
        // Arrange
        var ready = await PrepareAsync();
        Cdn.IgnoreRange = true;

        // Act
        using var response = await Client.GetAsync(ready.Media.Url);

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "media_unavailable");
    }
}
