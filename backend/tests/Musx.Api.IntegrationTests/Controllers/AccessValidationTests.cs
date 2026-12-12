using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AwesomeAssertions;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class AccessValidationTests : PlaybackFixture
{
    [TestCase(" ", "user@example.com", "long-password")]
    [TestCase("Анна", "user@ex ample.com", "long-password")]
    [TestCase("Анна", "user@example.com", "1234567")]
    [TestCase("Анна", "user@example.com", "        ")]
    public async Task Register_ReturnsBadRequest_ForInvalidFields(string name, string email, string password)
    {
        var request = new Registration { Name = name, Email = email, Password = password };

        using var response = await Client.PostAsJsonAsync("/accounts", request);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
    }

    [Test]
    public async Task Login_SetsRetryAfter_WhenEmailLimitReached()
    {
        var request = new Credentials { Email = "user@EXAMPLE.COM", Password = "example" };
        for (var attempt = 0; attempt < 10; attempt++)
        {
            using var lease = AccountLimiter.AttemptAcquire("user@example.com");
            lease.IsAcquired.Should().BeTrue();
        }

        using var response = await Client.PostAsJsonAsync("/session", request);

        await AssertProblemAsync(response, HttpStatusCode.TooManyRequests, "rate_limited");
        response.Headers.RetryAfter!.Delta.Should().BeGreaterThan(TimeSpan.Zero);
    }

    [TestCase("/me")]
    [TestCase("/history")]
    public async Task ReadAccount_RejectsGuest_WithoutDatabaseAccess(string path)
    {
        StartNewSession();

        using var response = await Client.GetAsync(path);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Test]
    public async Task RecordPlayback_RejectsGuest_EvenAfterActivation()
    {
        var ready = await PrepareAndActivateAsync();
        var sample = new PlaySample(0, VideoId, ready.SourceId, Clock.Now, 0, 0);

        using var response = await Client.PutAsJsonAsync($"/history/{Guid.NewGuid()}", sample);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
    }

    [TestCase("/me")]
    [TestCase("/queue")]
    public async Task Authenticate_RejectsMalformedToken_WithoutDatabaseAccess(string path)
    {
        Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new string('z', 64));

        using var response = await Client.GetAsync(path);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
    }
}
