using System.Net;
using System.Net.Http.Json;
using System.Text;
using AwesomeAssertions;
using Microsoft.AspNetCore.Http;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using Musx.Tests.Fixtures;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class PreparationsControllerTests : PlaybackFixture
{
    [TestCase("tauri://localhost")]
    [TestCase("https://tauri.localhost")]
    public async Task Download_ReturnsCompleteIndexedMix_ForDesktopGuest(string origin)
    {
        Cdn.LongMix = true;
        var index = Mp4Fixture.ExpectedSeekIndex(wide: false);
        var ready = await PrepareDownloadAsync();
        Client.DefaultRequestHeaders.Authorization = null;
        Client.DefaultRequestHeaders.Add("Origin", origin);

        using var response = await Client.GetAsync(ready.Media.Url);
        var bytes = await response.Content.ReadAsByteArrayAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal(origin);
        ready.Track.Sources.Single().Downloadable.Should().BeTrue();
        ready.SourceId.Should().Be("yt_" + VideoId);
        ready.Media.ExpiresAt.Should().Be(ready.ExpiresAt);
        ready.Media.SizeBytes.Should().Be(Cdn.SizeBytes + index.Length);
        response.Content.Headers.ContentLength.Should().Be(ready.Media.SizeBytes);
        bytes.LongLength.Should().Be(ready.Media.SizeBytes);
        bytes[Cdn.SizeBytes..].Should().Equal(index);
    }

    [Test]
    public async Task Download_RejectsActivationAndAllowsCancellation_WithoutChangingTheQueue()
    {
        await PrepareAndActivateAsync();
        var queue = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        var ready = await PrepareDownloadAsync();

        using var activate = await ActivateAsync(ready, queue!.Revision);
        using var cancel = await Client.DeleteAsync($"/preparations/{ready.PreparationId}");
        using var denied = await Client.GetAsync(ready.Media.Url);

        await AssertProblemAsync(activate, HttpStatusCode.BadRequest, "invalid");
        cancel.StatusCode.Should().Be(HttpStatusCode.NoContent);
        await AssertProblemAsync(denied, HttpStatusCode.Unauthorized, "invalid_ticket");
        (await Client.GetFromJsonAsync<PlaybackQueue>("/queue")).Should().BeEquivalentTo(queue);
    }

    [TestCase(null, null, false)]
    [TestCase(VideoId, "focus", false)]
    [TestCase(VideoId, null, true)]
    public async Task Download_RejectsMalformedTarget_BeforeResolvingAudio(string? id, string? mood, bool preload)
    {
        var request = new PrepareRequest(new Target("download", id, mood), Preload: preload);

        using var response = await Client.PostAsJsonAsync("/preparations", request);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
        Resolver.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task Download_RejectsOfflineHistory_ForGuestPlayback()
    {
        var ready = await PrepareDownloadAsync();
        var report = new PlaySample(0, VideoId, ready.SourceId, Clock.Now, 1000, 1000, Offline: true);

        using var response = await Client.PutAsJsonAsync($"/queue/plays/{Guid.NewGuid()}", report);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
    }

    [Test]
    public async Task Download_RejectsMismatchedSource_BeforeResolvingAudio()
    {
        var request = new PrepareRequest(new Target("download", VideoId), "ym_42");

        using var response = await Client.PostAsJsonAsync("/preparations", request);

        await AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity, "invalid_source");
        Resolver.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task PrepareAudio_ReturnsTemporaryLink_ForValidTrack()
    {
        // Arrange
        var request = new PrepareRequest(new Target("track", VideoId));

        // Act
        using var response = await Client.PostAsJsonAsync("/preparations", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var ready = await response.Content.ReadFromJsonAsync<Preparation>();
        ready!.Status.Should().Be("ready");
        ready.Media.Url.Should().Contain($"/media/{ready.PreparationId}?ticket=").And.NotContain("googlevideo");
        ready.Media.ExpiresAt.Should().BeAfter(ready.ExpiresAt);
    }

    [Test]
    public async Task PrepareAudio_ReturnsUnauthorized_BeforeValidatingMalformedJson()
    {
        // Arrange
        Client.DefaultRequestHeaders.Authorization = null;
        using var body = new StringContent("{", Encoding.UTF8, "application/json");

        // Act
        using var response = await Client.PostAsync("/preparations", body);

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
        Resolver.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task PrepareAudio_RejectsTrack_WhenVideoIdIsAUrl()
    {
        // Arrange
        var request = new PrepareRequest(new Target("track", "https://example.org/"));

        // Act
        using var response = await Client.PostAsJsonAsync("/preparations", request);

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
        Resolver.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task PrepareAudio_RejectsSource_WhenItBelongsToAnotherTrack()
    {
        // Arrange
        var request = new PrepareRequest(new Target("track", VideoId), "yt_jPQ2TD7DK1w");

        // Act
        using var response = await Client.PostAsJsonAsync("/preparations", request);

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity, "invalid_source");
        Resolver.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task PrepareAudio_HidesProviderDetails_WhenResolverFails()
    {
        // Arrange
        const string signedUrl = "https://example.googlevideo.com/audio?signature=secret";
        Resolver.Failure = new YouTubeException(YouTubeErrorCode.AudioUnavailable, new IOException(signedUrl));
        var request = new PrepareRequest(new Target("track", VideoId));

        // Act
        using var response = await Client.PostAsJsonAsync("/preparations", request);

        // Assert
        var problem = await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "unavailable");
        problem.GetRawText().Should().NotContain("googlevideo").And.NotContain("secret");
    }

    [Test]
    public async Task PrepareAudio_PreservesStatusCode_WhenHttpRequestIsRejected()
    {
        // Arrange
        Resolver.Failure = new BadHttpRequestException("private details", StatusCodes.Status413PayloadTooLarge);
        var request = new PrepareRequest(new Target("track", VideoId));

        // Act
        using var response = await Client.PostAsJsonAsync("/preparations", request);

        // Assert
        var problem = await AssertProblemAsync(response, HttpStatusCode.RequestEntityTooLarge, "invalid");
        problem.GetRawText().Should().NotContain("private details");
    }

    [Test]
    public async Task PrepareAudio_RejectsExpiredLink_WhenIndexingTakesTooLong()
    {
        // Arrange
        Cdn.LongMix = true;
        Cdn.OnRequest = () => Clock.Now = Clock.Now.AddHours(2);
        var request = new PrepareRequest(new Target("track", VideoId));

        // Act
        using var response = await Client.PostAsJsonAsync("/preparations", request);

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "unavailable");
        Cdn.RequestCount.Should().Be(1);
    }

    [Test]
    public async Task PrepareAudio_ReturnsBusy_WhenAllFourSlotsAreTaken()
    {
        // Arrange
        using var slots = Limiter.AttemptAcquire(4);
        var request = new PrepareRequest(new Target("track", VideoId));

        // Act
        using var response = await Client.PostAsJsonAsync("/preparations", request);

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "busy");
        Resolver.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task PrepareAudio_ReturnsTimeout_WhenOnlyProviderCancels()
    {
        // Arrange
        Resolver.Failure = new OperationCanceledException();
        var request = new PrepareRequest(new Target("track", VideoId));

        // Act
        using var response = await Client.PostAsJsonAsync("/preparations", request);

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "timeout");
    }

    [Test]
    public async Task PrepareAudio_HidesExceptionMessage_WhenErrorIsUnknown()
    {
        // Arrange
        Resolver.Failure = new InvalidOperationException("private server details");
        var request = new PrepareRequest(new Target("track", VideoId));

        // Act
        using var response = await Client.PostAsJsonAsync("/preparations", request);

        // Assert
        var problem = await AssertProblemAsync(response, HttpStatusCode.InternalServerError, "internal_error");
        problem.GetRawText().Should().NotContain("private server details");
    }

    [Test]
    public async Task PrepareAudio_ReturnsServiceUnavailable_WhenIndexPrefixIsTruncated()
    {
        // Arrange
        Cdn.LongMix = true;
        Cdn.TruncateOnRequest = 1;
        var request = new PrepareRequest(new Target("track", VideoId));

        // Act
        using var response = await Client.PostAsJsonAsync("/preparations", request);

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "media_unavailable");
    }

    [Test]
    public async Task PrepareAudio_ReturnsServiceUnavailable_WhenCdnIgnoresIndexRange()
    {
        // Arrange
        Cdn.LongMix = true;
        Cdn.IgnoreRange = true;
        var request = new PrepareRequest(new Target("track", VideoId));

        // Act
        using var response = await Client.PostAsJsonAsync("/preparations", request);

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "media_unavailable");
    }

    [Test]
    public async Task CancelPreparation_ReturnsNotFound_ForAnotherSession()
    {
        // Arrange
        var ready = await PrepareAsync();
        StartNewSession();

        // Act
        using var response = await Client.DeleteAsync($"/preparations/{ready.PreparationId}");

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.NotFound, "not_found");
    }

    [Test]
    public async Task CancelPreparation_ReturnsConflict_WhenAlreadyActive()
    {
        // Arrange
        var active = await PrepareAndActivateAsync();

        // Act
        using var response = await Client.DeleteAsync($"/preparations/{active.PreparationId}");

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.Conflict, "already_active");
    }

    [Test]
    public async Task CancelPreparation_RevokesMediaTicket_BeforeActivation()
    {
        // Arrange
        var ready = await PrepareAsync();

        // Act
        using var response = await Client.DeleteAsync($"/preparations/{ready.PreparationId}");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        using var media = await Client.GetAsync(ready.Media.Url);
        await AssertProblemAsync(media, HttpStatusCode.Unauthorized, "invalid_ticket");
    }
}
