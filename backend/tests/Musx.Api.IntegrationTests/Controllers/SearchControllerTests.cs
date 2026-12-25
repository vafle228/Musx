using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class SearchControllerTests : PlaybackFixture
{
    [Test]
    public async Task Search_ReturnsUnauthorized_WithoutSession()
    {
        // Arrange
        Client.DefaultRequestHeaders.Authorization = null;

        // Act
        using var response = await Client.PostAsJsonAsync("/search", new { query = "mix" });

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
        Search.Query.Should().BeNull();
    }

    [Test]
    public async Task Search_PreservesOrderAndKinds_WithoutPreparingAudio()
    {
        // Arrange
        Search.Results =
        [
            new("uhC9fC6YXfk", "Long mix", "DJ", TimeSpan.FromMinutes(161), "mix"),
            new(VideoId, "Песня", "Исполнитель", TimeSpan.FromSeconds(159), "music"),
            new("e1xCOsgWG0M", "Live", "Artist", TimeSpan.FromMinutes(3), "uncertain")
        ];

        // Act
        using var response = await Client.PostAsJsonAsync("/search", new { query = "  Музыка  " });

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        var page = await response.Content.ReadFromJsonAsync<SearchPage>();
        page!.Items.Select(track => track.Kind).Should().Equal("mix", "music", "uncertain");
        var mix = page.Items[0];
        mix.TrackId.Should().Be("uhC9fC6YXfk");
        mix.Title.Should().Be("Long mix");
        mix.Artist.Should().Be("DJ");
        mix.DefaultSourceId.Should().Be("yt_uhC9fC6YXfk");
        mix.Sources.Should().ContainSingle().Which.Should().Be(new Source(mix.DefaultSourceId, 9_660_000, Channel: "DJ"));
        Search.Query.Should().Be("Музыка");
        Search.Limit.Should().Be(20);
        Resolver.RequestCount.Should().Be(0);
        Cdn.RequestCount.Should().Be(0);
    }

    [TestCase(1)]
    [TestCase(100)]
    public async Task Search_ReturnsEmptyPage_WhenNothingMatches(int limit)
    {
        // Act
        using var response = await Client.PostAsJsonAsync("/search", new { query = "интервью", limit });

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var page = await response.Content.ReadFromJsonAsync<SearchPage>();
        page!.Items.Should().BeEmpty();
        Search.Limit.Should().Be(limit);
    }

    [Test]
    public async Task Search_ReturnsPlayableSource_WithoutChangingCurrentTrack()
    {
        // Arrange
        var active = await PrepareAndActivateAsync();
        Search.Results = [new("jPQ2TD7DK1w", "Undress Rehearsal", "Timeflies", TimeSpan.FromSeconds(215), "music")];

        // Act
        using var response = await Client.PostAsJsonAsync("/search", new { query = "Timeflies" });
        var page = await response.Content.ReadFromJsonAsync<SearchPage>();
        var track = page!.Items.Single();
        var request = new PrepareRequest(new Target("track", track.TrackId), track.DefaultSourceId);
        using var preparation = await Client.PostAsJsonAsync("/preparations", request);

        // Assert
        preparation.StatusCode.Should().Be(HttpStatusCode.Created);
        var ready = await preparation.Content.ReadFromJsonAsync<Preparation>();
        ready!.Track.TrackId.Should().Be("jPQ2TD7DK1w");
        ready.SelectionMode.Should().Be("manual");
        var queue = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        queue!.Current!.EntryId.Should().Be(active.PreparationId);
        queue.Revision.Should().Be(1);
    }

    [TestCase("https://youtube.com/watch?v=11aucq-07hU")]
    [TestCase("https://youtube.com/watch?V=11aucq-07hU")]
    [TestCase("https://www.youtube.com/watch?list=x&v=11aucq-07hU&t=7")]
    [TestCase("http://m.youtube.com/watch?v=11aucq-07hU")]
    [TestCase("https://music.youtube.com/watch?v=11aucq-07hU")]
    [TestCase(" https://youtu.be/11aucq-07hU?si=x ")]
    [TestCase("youtu.be/11aucq-07hU")]
    [TestCase("youtube.com/watch?v=11aucq-07hU")]
    public async Task Search_ResolvesExactVideo_WithoutFilteringOrRequestingMedia(string query)
    {
        // Arrange
        Cdn.LongMix = true;

        // Act
        using var response = await Client.PostAsJsonAsync("/search", new { query });

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var page = await response.Content.ReadFromJsonAsync<SearchPage>();
        var track = page!.Items.Should().ContainSingle().Which;
        track.TrackId.Should().Be(VideoId);
        track.Kind.Should().Be("uncertain");
        track.DefaultSourceId.Should().Be("yt_" + VideoId);
        track.Sources.Single().DurationMs.Should().Be(5_400_000);
        Resolver.VideoId.Should().Be(VideoId);
        Search.Query.Should().BeNull();
        Catalog.Observed.Should().BeEmpty();
        Cdn.RequestCount.Should().Be(0);
        var json = await response.Content.ReadAsStringAsync();
        json.Should().NotContain("googlevideo").And.NotContain("ticket");
    }

    [TestCase("https://music.yandex.ru/album/19/track/42/extra")]
    [TestCase("https://music.yandex.ru/track/0")]
    [TestCase("https://music.yandex.ru.example.org/track/42")]
    [TestCase("https://example.org/watch?v=11aucq-07hU")]
    [TestCase("https://youtube.com.example.org/watch?v=11aucq-07hU")]
    [TestCase("https://example.org@youtube.com/watch?v=11aucq-07hU")]
    [TestCase("https://youtu.be:8090/11aucq-07hU")]
    [TestCase("https://youtu.be/invalid")]
    [TestCase("https://youtu.be/11aucq-07hU/more")]
    [TestCase("https://youtube.com/playlist?list=x")]
    [TestCase("https://youtube.com/watch?v=11aucq-07hU&v=11aucq-07hU")]
    [TestCase("https://youtube.com/watch?v=11aucq-07hU&V=jPQ2TD7DK1w")]
    [TestCase("https://")]
    [TestCase("ftp://youtu.be/11aucq-07hU")]
    [TestCase("www.example.com/video")]
    public async Task Search_RejectsInvalidLink_WithoutFallingBackToText(string query)
    {
        // Act
        using var response = await Client.PostAsJsonAsync("/search", new { query });

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity, "invalid_link");
        Resolver.RequestCount.Should().Be(0);
        Search.Query.Should().BeNull();
    }

    [TestCase(null, 20)]
    [TestCase("", 20)]
    [TestCase("   ", 20)]
    [TestCase("abc\0", 20)]
    [TestCase("mix", 0)]
    [TestCase("mix", 101)]
    public async Task Search_ReturnsBadRequest_ForInvalidInput(string? query, int limit)
    {
        // Act
        using var response = await Client.PostAsJsonAsync("/search", new { query, limit });

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
        Search.Query.Should().BeNull();
    }

    [Test]
    public async Task Search_RejectsLongQuery_WhenItExceedsTheLimit()
    {
        // Arrange
        var query = new string('x', 2049);

        // Act
        using var response = await Client.PostAsJsonAsync("/search", new { query });

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
        Search.Query.Should().BeNull();
    }

    [TestCase(YouTubeErrorCode.AudioUnavailable)]
    [TestCase(YouTubeErrorCode.InvalidAudioStream)]
    public async Task Search_ReturnsTrackUnavailable_WhenRequestedVideoHasNoAudio(YouTubeErrorCode code)
    {
        // Arrange
        Resolver.Failure = new YouTubeException(code);

        // Act
        using var response = await Client.PostAsJsonAsync("/search", new { query = $"https://youtu.be/{VideoId}" });

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity, "track_unavailable");
    }

    [Test]
    public async Task Search_ReturnsProviderUnavailable_WhenResolvingLinkFailsBeforeTimeout()
    {
        // Arrange
        Resolver.Failure = new YouTubeException(YouTubeErrorCode.ProviderUnavailable, new IOException("secret"));

        // Act
        using var response = await Client.PostAsJsonAsync("/search", new { query = $"https://youtu.be/{VideoId}" });

        // Assert
        var problem = await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "provider_unavailable");
        problem.GetRawText().Should().NotContain("secret");
    }

    [Test]
    public async Task Search_HidesProviderDetailsAndReleasesSlot_WhenProviderFails()
    {
        // Arrange
        Search.Failure = new YouTubeException(YouTubeErrorCode.ProviderUnavailable, new IOException("secret"));

        // Act
        using var response = await Client.PostAsJsonAsync("/search", new { query = "mix" });

        // Assert
        var problem = await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "provider_unavailable");
        problem.GetRawText().Should().NotContain("secret");
        using var slots = SearchLimiter.AttemptAcquire(2);
        slots.IsAcquired.Should().BeTrue();
    }

    [Test]
    public async Task Search_ReturnsServiceUnavailable_WhenOnlyProviderCancels()
    {
        // Arrange
        Search.Failure = new OperationCanceledException();

        // Act
        using var response = await Client.PostAsJsonAsync("/search", new { query = "mix" });

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "provider_unavailable");
    }

    [Test]
    public async Task Search_CancelsProvider_WhenClientAbandonsQuery()
    {
        // Arrange
        Search.Pending = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        var pending = Client.PostAsJsonAsync("/search", new { query = "mix" }, cancellation.Token);
        var providerToken = await Search.Pending.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Act
        cancellation.Cancel();

        // Assert
        var request = () => pending.WaitAsync(TimeSpan.FromSeconds(5));
        await request.Should().ThrowAsync<OperationCanceledException>();
        providerToken.IsCancellationRequested.Should().BeTrue();
    }

    [Test]
    public async Task Search_LeavesPlaybackAvailable_WhenBothSearchSlotsAreTaken()
    {
        // Arrange
        using var slots = SearchLimiter.AttemptAcquire(2);

        // Act
        using var response = await Client.PostAsJsonAsync("/search", new { query = "mix" });

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.TooManyRequests, "rate_limited");
        Search.Query.Should().BeNull();
        using var preparations = Limiter.AttemptAcquire(4);
        preparations.IsAcquired.Should().BeTrue();
    }
}
