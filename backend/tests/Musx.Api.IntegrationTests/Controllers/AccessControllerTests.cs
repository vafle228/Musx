using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class AccessControllerTests : AccountFixture
{
    [Test]
    public async Task Register_CreatesSessionAndProfile_WithNormalizedEmail()
    {
        var email = $"{Guid.NewGuid():N}@EXAMPLE.COM";
        var registration = new Registration { Name = "  Анна  ", Email = email, Password = Password };

        using var response = await Client.PostAsJsonAsync("/accounts", registration);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        var session = (await response.Content.ReadFromJsonAsync<Session>())!;
        session.Profile.Name.Should().Be("Анна");
        session.Profile.Email.Should().Be(email.ToLowerInvariant());
        session.Profile.UserId.Should().NotBeEmpty();
        session.ExpiresAt.Should().BeAfter(Clock.Now);
        Authenticate(session.AccessToken);
        var profile = await Client.GetFromJsonAsync<Profile>("/me");
        profile.Should().Be(session.Profile);
    }

    [Test]
    public async Task Register_CreatesOnlyOneAccount_WhenEmailDiffersOnlyByCase()
    {
        var email = $"{Guid.NewGuid():N}@example.com";
        var first = new Registration { Name = "Анна", Email = email, Password = Password };
        var second = new Registration { Name = "Иван", Email = email.ToUpperInvariant(), Password = Password };

        var responses = await Task.WhenAll(Client.PostAsJsonAsync("/accounts", first), Client.PostAsJsonAsync("/accounts", second));

        using var created = responses.Single(item => item.IsSuccessStatusCode);
        using var conflict = responses.Single(item => !item.IsSuccessStatusCode);
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        await AssertProblemAsync(conflict, HttpStatusCode.Conflict, "account_exists");
    }

    [Test]
    public async Task Login_ReturnsSameError_ForWrongPasswordAndUnknownEmail()
    {
        var session = await RegisterAsync();
        var wrongPassword = new Credentials { Email = session.Profile.Email, Password = "incorrect" };
        var unknownEmail = new Credentials { Email = $"{Guid.NewGuid():N}@example.com", Password = Password };

        using var first = await Client.PostAsJsonAsync("/session", wrongPassword);
        using var second = await Client.PostAsJsonAsync("/session", unknownEmail);

        var firstProblem = await AssertProblemAsync(first, HttpStatusCode.Unauthorized, "invalid_credentials");
        var secondProblem = await AssertProblemAsync(second, HttpStatusCode.Unauthorized, "invalid_credentials");
        firstProblem.GetProperty("title").GetString().Should().Be(secondProblem.GetProperty("title").GetString());
    }

    [Test]
    public async Task Logout_RevokesOnlyCurrentToken_WhenAnotherDeviceIsLoggedIn()
    {
        var first = await RegisterAsync();
        var credentials = new Credentials { Email = first.Profile.Email.ToUpperInvariant(), Password = Password };
        using var login = await Client.PostAsJsonAsync("/session", credentials);
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        var second = (await login.Content.ReadFromJsonAsync<Session>())!;

        using var logout = await Client.DeleteAsync("/session");

        logout.StatusCode.Should().Be(HttpStatusCode.NoContent);
        using var revoked = await Client.GetAsync("/me");
        await AssertProblemAsync(revoked, HttpStatusCode.Unauthorized, "unauthorized");
        Authenticate(second.AccessToken);
        var profile = await Client.GetFromJsonAsync<Profile>("/me");
        profile.Should().Be(first.Profile);
    }

    [TestCase("/me")]
    [TestCase("/queue")]
    public async Task Authenticate_RejectsToken_AtExpirationTime(string path)
    {
        var session = await RegisterAsync();
        Clock.Now = session.ExpiresAt;

        using var response = await Client.GetAsync(path);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Test]
    public async Task GetQueue_SharesTrack_WhenSameListenerLogsInAgain()
    {
        var session = await RegisterAsync();
        var ready = await PrepareAndActivateAsync();
        var credentials = new Credentials { Email = session.Profile.Email, Password = Password };
        using var login = await Client.PostAsJsonAsync("/session", credentials);
        var next = (await login.Content.ReadFromJsonAsync<Session>())!;
        Authenticate(next.AccessToken);

        var queue = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");

        queue!.Current!.EntryId.Should().Be(ready.PreparationId);
    }

    [Test]
    public async Task GetQueue_HidesAccountTrack_WhenGuestIdIsTheUserId()
    {
        var session = await RegisterAsync();
        await PrepareAndActivateAsync();
        Authenticate(session.Profile.UserId.ToString("N"));

        var queue = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");

        queue!.Current.Should().BeNull();
        queue.Revision.Should().Be(0);
    }
}
