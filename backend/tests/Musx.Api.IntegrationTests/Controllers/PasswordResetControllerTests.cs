using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Mail;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Musx.Api.IntegrationTests.Fakes;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Api.Settings;
using Musx.Infrastructure.Mail;
using Musx.Infrastructure.Mail.Interfaces;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Providers.Yandex.Interfaces;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class PasswordResetControllerTests : AccountFixture
{
    private const string NewPassword = "new-MusX-password";
    private const string YandexPath = "/connections/yandex";
    private FakePasswordResetSender mail = null!;

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IYandexAuthorization, FakeYandexAuthorization>();
        services.Configure<YandexSettings>(options => options.Enabled = true);
        mail = new FakePasswordResetSender();
        services.AddSingleton<IPasswordResetSender>(mail);
        services.AddSingleton(Options.Create(new PasswordResetSettings
        {
            Host = "mail.test",
            PublicUrl = "https://musx.example/app/"
        }));
    }

    [Test]
    public async Task RequestPasswordReset_ReturnsSameResponse_WhenEmailIsUnknown()
    {
        var session = await RegisterAsync();
        var unknown = new ResetRequest { Email = $"{Guid.NewGuid():N}@example.com" };
        var known = new ResetRequest { Email = session.Profile.Email.ToUpperInvariant() };

        using var first = await Client.PostAsJsonAsync("/password-resets", unknown);
        using var second = await Client.PostAsJsonAsync("/password-resets", known);

        first.StatusCode.Should().Be(HttpStatusCode.Accepted);
        second.StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await first.Content.ReadAsStringAsync()).Should().BeEmpty();
        (await second.Content.ReadAsStringAsync()).Should().BeEmpty();
        var letter = await mail.ReceiveAsync();
        letter.Recipient.Should().Be(session.Profile.Email);
        letter.Link.AbsoluteUri.Should().MatchRegex("^https://musx[.]example/app/#reset=[a-f0-9]{64}$");
    }

    [Test]
    public async Task RequestPasswordReset_ThrottlesByAddress_EvenForUnknownEmail()
    {
        var request = new ResetRequest { Email = $"{Guid.NewGuid():N}@example.com" };
        for (var i = 0; i < 3; i++)
        {
            using var accepted = await Client.PostAsJsonAsync("/password-resets", request);
            accepted.StatusCode.Should().Be(HttpStatusCode.Accepted);
        }

        var repeated = new ResetRequest { Email = request.Email.ToUpperInvariant() };
        using var response = await Client.PostAsJsonAsync("/password-resets", repeated);

        await AssertProblemAsync(response, HttpStatusCode.TooManyRequests, "rate_limited");
    }

    [Test]
    public async Task ResetPassword_AcceptsIssuedLink_WhenMailQuotaIsExhausted()
    {
        var session = await RegisterAsync();
        var token = await RequestTokenAsync(session.Profile.Email);
        for (var i = 1; i < 60; i++)
        {
            using var lease = ResetMailLimiter.AttemptAcquire($"other{i}@example.com");
            lease.IsAcquired.Should().BeTrue();
        }

        var request = new ResetRequest { Email = session.Profile.Email };
        using var limited = await Client.PostAsJsonAsync("/password-resets", request);
        using var accepted = await ResetAsync(token);

        await AssertProblemAsync(limited, HttpStatusCode.TooManyRequests, "rate_limited");
        accepted.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Test]
    public async Task ResetPassword_ThrottlesRepeatedToken_WithoutBlockingOtherLinks()
    {
        var session = await RegisterAsync();
        var token = await RequestTokenAsync(session.Profile.Email);
        var unknown = new string('a', 64);
        for (var i = 0; i < 3; i++)
        {
            using var rejected = await ResetAsync(unknown);
            rejected.StatusCode.Should().Be(HttpStatusCode.Gone);
        }

        using var limited = await ResetAsync(unknown);

        await AssertProblemAsync(limited, HttpStatusCode.TooManyRequests, "rate_limited");
        using var accepted = await ResetAsync(token);
        accepted.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Test]
    public async Task ResetPassword_RevokesOldSessionsAndPassword_WhenTokenIsUsed()
    {
        var session = await RegisterAsync();
        var email = session.Profile.Email;
        var previous = new Credentials { Email = email, Password = Password };
        using var login = await Client.PostAsJsonAsync("/session", previous);
        var second = (await login.Content.ReadFromJsonAsync<Session>())!;
        var token = await RequestTokenAsync(email);
        Clock.Now = Clock.Now.AddMinutes(59);

        using var response = await ResetAsync(token);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        using var revoked = await Client.GetAsync("/me");
        await AssertProblemAsync(revoked, HttpStatusCode.Unauthorized, "unauthorized");
        Authenticate(second.AccessToken);
        using var otherDevice = await Client.GetAsync("/me");
        await AssertProblemAsync(otherDevice, HttpStatusCode.Unauthorized, "unauthorized");
        using var oldPassword = await Client.PostAsJsonAsync("/session", previous);
        await AssertProblemAsync(oldPassword, HttpStatusCode.Unauthorized, "invalid_credentials");
        using var current = await Client.PostAsJsonAsync("/session", new Credentials { Email = email, Password = NewPassword });
        (await current.Content.ReadFromJsonAsync<Session>())!.Profile.Should().Be(session.Profile);
    }

    [Test]
    public async Task ResetPassword_RevokesYandexAccessOnRetry_WhenSavedQueueCannotBeRead()
    {
        var session = await RegisterAsync();
        var playing = await PlayYandexAsync();
        var token = await RequestTokenAsync(session.Profile.Email);
        await using var host = CreateApplication();
        await using var scope = host.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        using var failed = await ResetWithUnreadableQueueAsync(database, session.Profile.UserId, token);

        await AssertProblemAsync(failed, HttpStatusCode.InternalServerError, "internal_error");
        (await Client.GetFromJsonAsync<YandexConnection>(YandexPath))!.Connected.Should().BeTrue();

        using var retried = await ResetAsync(token);
        using var media = await Client.GetAsync(playing.Media.Url);

        retried.StatusCode.Should().Be(HttpStatusCode.NoContent);
        await AssertProblemAsync(media, HttpStatusCode.Unauthorized, "invalid_ticket");

        // Другой хост видит сохранённую очередь без локального кэша подключений.
        using var client = host.CreateClient();
        var credentials = new Credentials { Email = session.Profile.Email, Password = NewPassword };
        using var login = await client.PostAsJsonAsync("/session", credentials);
        login.EnsureSuccessStatusCode();
        var signedIn = (await login.Content.ReadFromJsonAsync<Session>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", signedIn.AccessToken);
        var queue = await client.GetFromJsonAsync<PlaybackQueue>("/queue");

        queue!.Current.Should().BeNull();
        queue.CurrentPreparationId.Should().BeNull();
    }

    [Test]
    public async Task ResetPassword_AcceptsExactlyOnce_WhenRequestsRace()
    {
        var session = await RegisterAsync();
        var token = await RequestTokenAsync(session.Profile.Email);

        var responses = await Task.WhenAll(ResetAsync(token), ResetAsync(token));

        using var accepted = responses.Single(item => item.IsSuccessStatusCode);
        using var rejected = responses.Single(item => !item.IsSuccessStatusCode);
        accepted.StatusCode.Should().Be(HttpStatusCode.NoContent);
        await AssertProblemAsync(rejected, HttpStatusCode.Gone, "invalid_reset_link");
    }

    [Test]
    public async Task ResetPassword_RejectsLink_WhenOneHourHasPassed()
    {
        var session = await RegisterAsync();
        var token = await RequestTokenAsync(session.Profile.Email);
        Clock.Now = Clock.Now.AddHours(1);

        using var response = await ResetAsync(token);

        await AssertProblemAsync(response, HttpStatusCode.Gone, "invalid_reset_link");
        (await Client.GetFromJsonAsync<Profile>("/me")).Should().Be(session.Profile);
    }

    [Test]
    public async Task ResetPassword_RejectsOldLink_WhenNewerLinkWasSent()
    {
        var session = await RegisterAsync();
        var first = await RequestTokenAsync(session.Profile.Email);
        var second = await RequestTokenAsync(session.Profile.Email);

        using var previous = await ResetAsync(first);
        using var current = await ResetAsync(second);

        await AssertProblemAsync(previous, HttpStatusCode.Gone, "invalid_reset_link");
        current.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Test]
    public async Task ResetPassword_KeepsPreviousLink_WhenNewLetterFails()
    {
        var other = await RegisterAsync();
        var session = await RegisterAsync();
        var first = await RequestTokenAsync(session.Profile.Email);
        mail.NextDelivery = Task.FromException(new SmtpException());

        var failed = await RequestTokenAsync(session.Profile.Email);
        // Очередь последовательная. Следующее письмо подтверждает завершение обработки ошибки.
        await RequestTokenAsync(other.Profile.Email);

        using var rejected = await ResetAsync(failed);
        await AssertProblemAsync(rejected, HttpStatusCode.Gone, "invalid_reset_link");
        using var accepted = await ResetAsync(first);
        accepted.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Test]
    public async Task ResetPassword_DoesNotRestoreOldLink_WhenNewOneWasUsedBeforeSmtpError()
    {
        var other = await RegisterAsync();
        var session = await RegisterAsync();
        var first = await RequestTokenAsync(session.Profile.Email);
        var delivery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        mail.NextDelivery = delivery.Task;
        var next = await RequestTokenAsync(session.Profile.Email);

        using var accepted = await ResetAsync(next);
        delivery.SetException(new SmtpException());
        await RequestTokenAsync(other.Profile.Email);

        accepted.StatusCode.Should().Be(HttpStatusCode.NoContent);
        using var rejected = await ResetAsync(first);
        await AssertProblemAsync(rejected, HttpStatusCode.Gone, "invalid_reset_link");
    }

    [Test]
    public async Task ResetPassword_DoesNotConsumeLink_WhenPasswordIsTooShort()
    {
        var session = await RegisterAsync();
        var token = await RequestTokenAsync(session.Profile.Email);

        var invalid = new ResetConfirmation { Token = token, NewPassword = "abc" };
        using var rejected = await Client.PostAsJsonAsync("/password-resets/confirm", invalid);

        await AssertProblemAsync(rejected, HttpStatusCode.BadRequest, "invalid");
        using var valid = await ResetAsync(token);
        valid.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    private async Task<Preparation> PlayYandexAsync()
    {
        using var start = await Client.PostAsync(YandexPath, null);
        start.EnsureSuccessStatusCode();
        var code = (await start.Content.ReadFromJsonAsync<DeviceLogin>())!;
        Clock.Now += TimeSpan.FromSeconds(code.IntervalSeconds);
        using var confirm = await Client.PostAsJsonAsync(YandexPath + "/confirm", new ConfirmConnection(code.ConnectionId));
        confirm.EnsureSuccessStatusCode();

        var request = new PrepareRequest(new Target("track", "ym:42"), "ym_42");
        using var response = await Client.PostAsJsonAsync("/preparations", request);
        response.EnsureSuccessStatusCode();
        var track = (await response.Content.ReadFromJsonAsync<Preparation>())!;
        using var activated = await ActivateAsync(track, 0);
        activated.EnsureSuccessStatusCode();

        return track;
    }

    private async Task<HttpResponseMessage> ResetWithUnreadableQueueAsync(AppDbContext database, Guid userId, string token)
    {
        var saved = await database.SavedPlaybacks.SingleAsync(row => row.UserId == userId);
        var original = saved.Snapshot;
        // Массив допустим для JSONB, но не является снимком очереди.
        saved.Snapshot = "[]";
        await database.SaveChangesAsync();

        try
        {
            return await ResetAsync(token);
        }
        finally
        {
            saved.Snapshot = original;
            await database.SaveChangesAsync();
        }
    }

    private async Task<string> RequestTokenAsync(string email)
    {
        using var response = await Client.PostAsJsonAsync("/password-resets", new ResetRequest { Email = email });
        response.EnsureSuccessStatusCode();
        var letter = await mail.ReceiveAsync();

        return letter.Link.Fragment["#reset=".Length..];
    }

    private Task<HttpResponseMessage> ResetAsync(string token) =>
        Client.PostAsJsonAsync("/password-resets/confirm", new ResetConfirmation { Token = token, NewPassword = NewPassword });
}
