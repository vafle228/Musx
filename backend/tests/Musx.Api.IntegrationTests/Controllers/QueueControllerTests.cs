using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AwesomeAssertions;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class QueueControllerTests : PlaybackFixture
{
    [Test]
    public async Task GetQueue_ReturnsUnauthorized_WithoutSession()
    {
        // Arrange
        Client.DefaultRequestHeaders.Authorization = null;

        // Act
        using var response = await Client.GetAsync("/queue");

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Test]
    public async Task GetQueue_ReturnsEmptyQueue_AfterBufferingBeforeActivation()
    {
        // Arrange
        var ready = await PrepareAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, ready.Media.Url);
        request.Headers.Range = new RangeHeaderValue(0, 1);
        using var media = await Client.SendAsync(request);
        media.EnsureSuccessStatusCode();

        // Act
        var queue = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");

        // Assert
        queue!.Current.Should().BeNull();
        queue.Revision.Should().Be(0);
    }

    [Test]
    public async Task GetQueue_ReturnsEmptyQueue_ForAnotherSession()
    {
        // Arrange
        await PrepareAndActivateAsync();
        StartNewSession();

        // Act
        var queue = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");

        // Assert
        queue!.Current.Should().BeNull();
        queue.Revision.Should().Be(0);
    }

    [Test]
    public async Task ActivatePreparation_SetsCurrentTrack_WhenRevisionMatches()
    {
        // Arrange
        var ready = await PrepareAsync();

        // Act
        using var response = await ActivateAsync(ready, 0);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var queue = await response.Content.ReadFromJsonAsync<PlaybackQueue>();
        queue!.Current!.Track.TrackId.Should().Be(VideoId);
        queue.Revision.Should().Be(1);
    }

    [Test]
    public async Task ActivatePreparation_ReturnsBadRequest_WhenRevisionIsMissing()
    {
        // Arrange
        var ready = await PrepareAsync();
        var activation = new Activation(ready.PreparationId);

        // Act
        using var response = await Client.PutAsJsonAsync("/queue/current", activation);

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
    }

    [Test]
    public async Task ActivatePreparation_ReturnsNotFound_ForAnotherSession()
    {
        // Arrange
        var ready = await PrepareAsync();
        StartNewSession();

        // Act
        using var response = await ActivateAsync(ready, 0);

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.NotFound, "not_found");
    }

    [Test]
    public async Task ActivatePreparation_ReturnsConflict_WhenAlreadyActive()
    {
        // Arrange
        var active = await PrepareAndActivateAsync();

        // Act
        using var response = await ActivateAsync(active, 1);

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.Conflict, "already_active");
    }

    [Test]
    public async Task ActivatePreparation_ReturnsGone_AtExpirationTime()
    {
        // Arrange
        var ready = await PrepareAsync();
        Clock.Now = ready.ExpiresAt;

        // Act
        using var response = await ActivateAsync(ready, 0);

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.Gone, "expired");
    }

    [Test]
    public async Task ActivatePreparation_AcceptsRetry_AfterRevisionConflict()
    {
        // Arrange
        var first = await PrepareAndActivateAsync();
        var second = await PrepareAsync();
        using var conflict = await ActivateAsync(second, 0);

        // Act
        using var response = await ActivateAsync(second, 1);

        // Assert
        await AssertProblemAsync(conflict, HttpStatusCode.Conflict, "queue_changed");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var queue = await response.Content.ReadFromJsonAsync<PlaybackQueue>();
        queue!.Revision.Should().Be(2);
        queue.Previous!.EntryId.Should().Be(first.PreparationId);
        queue.Current!.EntryId.Should().Be(second.PreparationId);
    }

    [Test]
    public async Task ActivatePreparation_KeepsQueueAndTicketConsistent_WhenCancellationRacesActivation()
    {
        // Arrange
        var ready = await PrepareAsync();
        var path = $"/preparations/{ready.PreparationId}";

        // Act
        var responses = await Task.WhenAll(ActivateAsync(ready, 0), Client.DeleteAsync(path));

        // Assert
        using var activation = responses[0];
        using var cancellation = responses[1];
        var queue = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        using var media = await Client.SendAsync(new HttpRequestMessage(HttpMethod.Head, ready.Media.Url));

        if (activation.StatusCode == HttpStatusCode.OK)
        {
            await AssertProblemAsync(cancellation, HttpStatusCode.Conflict, "already_active");
            queue!.Current!.EntryId.Should().Be(ready.PreparationId);
            media.StatusCode.Should().Be(HttpStatusCode.OK);
        }
        else
        {
            await AssertProblemAsync(activation, HttpStatusCode.NotFound, "not_found");
            cancellation.StatusCode.Should().Be(HttpStatusCode.NoContent);
            queue!.Current.Should().BeNull();
            media.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }
    }

    [Test]
    public async Task ActivatePreparation_CommitsOnce_WhenTwoRequestsUseTheSameRevision()
    {
        // Arrange
        var first = await PrepareAsync();
        var second = await PrepareAsync();

        // Act
        var responses = await Task.WhenAll(ActivateAsync(first, 0), ActivateAsync(second, 0));

        // Assert
        using var firstResponse = responses[0];
        using var secondResponse = responses[1];
        var statuses = responses.Select(response => response.StatusCode);
        statuses.Should().BeEquivalentTo([HttpStatusCode.OK, HttpStatusCode.Conflict]);

        var conflict = firstResponse.IsSuccessStatusCode ? secondResponse : firstResponse;
        await AssertProblemAsync(conflict, HttpStatusCode.Conflict, "queue_changed");

        var winner = firstResponse.IsSuccessStatusCode ? first : second;
        var queue = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        queue!.Revision.Should().Be(1);
        queue.Current!.EntryId.Should().Be(winner.PreparationId);
        queue.Previous.Should().BeNull();
    }
}
