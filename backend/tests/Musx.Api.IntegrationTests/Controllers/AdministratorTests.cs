using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Musx.Api.Extensions;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Infrastructure.Persistence.Catalog;
using Musx.Infrastructure.Persistence.Recognition;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class AdministratorTests : TasteImportFixture
{
    private const string Listen = "/admin/listen";
    private const string Access = "/admin/access";

    [Test]
    public async Task Listen_RequiresServerGrant_EvenForAnExistingAccount()
    {
        using var guest = await Client.PostAsJsonAsync(Listen, new ReviewTrack(VideoId));
        await RegisterAsync();
        var access = await Client.GetFromJsonAsync<AdministratorAccess>(Access);
        using var denied = await Client.PostAsJsonAsync(Listen, new ReviewTrack(VideoId));

        await AssertProblemAsync(guest, HttpStatusCode.Unauthorized, "unauthorized");
        access!.GrantId.Should().BeNull();
        await AssertProblemAsync(denied, HttpStatusCode.Forbidden, "administrator_required");
        Resolver.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task Listen_DoesNotRequestAudio_ForAPublicationOutsideTheCatalog()
    {
        var account = await RegisterAsync();
        await using var host = CreateApplication();
        await host.Services.ChangeAdministratorAsync(["--recording-admin", "grant", account.Profile.UserId.ToString()]);

        using var denied = await Client.PostAsJsonAsync(Listen, new ReviewTrack(Guid.NewGuid().ToString("N")[..11]));

        await AssertProblemAsync(denied, HttpStatusCode.UnprocessableEntity, "track_unavailable");
        Resolver.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task Listen_PlaysAnIsolatedRange_WithoutHistoryOrQueueActivation()
    {
        await using var host = CreateApplication();
        var trackId = await PublishAsync(host.Services);
        var account = await RegisterAsync();
        await host.Services.ChangeAdministratorAsync(["--recording-admin", "grant", account.Profile.UserId.ToString()]);
        await PrepareAndActivateAsync();
        var queue = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");

        var media = await ListenAsync(Client, trackId);
        using var get = new HttpRequestMessage(HttpMethod.Get, media.Url);
        get.Headers.Range = new RangeHeaderValue(10, 19);
        using var range = await Client.SendAsync(get);
        using var head = await Client.SendAsync(new HttpRequestMessage(HttpMethod.Head, media.Url));
        var id = new Uri(media.Url).Segments.Last();
        using var activate = await Client.PutAsJsonAsync("/queue/current?revision=1", new Activation(id));
        using var regular = await Client.GetAsync(media.Url.Replace("/review/", "/"));
        var sample = new PlaySample(0, trackId, $"yt_{trackId}", Clock.Now, 1000, 1000);
        using var history = await Client.PutAsJsonAsync($"/history/{Guid.NewGuid()}", sample);

        head.StatusCode.Should().Be(HttpStatusCode.OK);
        range.StatusCode.Should().Be(HttpStatusCode.PartialContent);
        range.Content.Headers.ContentLength.Should().Be(10);
        range.Headers.CacheControl!.NoStore.Should().BeTrue();
        await AssertProblemAsync(activate, HttpStatusCode.NotFound, "not_found");
        await AssertProblemAsync(history, HttpStatusCode.NotFound, "not_found");
        await AssertProblemAsync(regular, HttpStatusCode.Unauthorized, "invalid_ticket");
        (await Client.GetFromJsonAsync<PlaybackQueue>("/queue")).Should().BeEquivalentTo(queue);
        (await Client.GetFromJsonAsync<HistoryPage>("/history"))!.Items.Should().BeEmpty();
    }

    [Test]
    public async Task GetReviewMedia_ReturnsServiceUnavailable_WhenCdnClosesStreamBeforeFirstByte()
    {
        await using var host = CreateApplication();
        var media = await PrepareReviewAsync(host.Services);
        Cdn.TruncateOnRequest = 1;
        using var request = new HttpRequestMessage(HttpMethod.Get, media.Url);
        request.Headers.Range = new RangeHeaderValue(10, 19);

        using var response = await Client.SendAsync(request);

        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "media_unavailable");
        response.Content.Headers.ContentRange.Should().BeNull();
        Cdn.RequestCount.Should().Be(1);
    }

    [Test]
    public async Task GetReviewMedia_AbortsTransfer_WhenCdnTruncatesSecondChunk()
    {
        await using var host = CreateApplication();
        var media = await PrepareReviewAsync(host.Services);
        Cdn.TruncateOnRequest = 2;

        var read = () => Client.GetByteArrayAsync(media.Url);

        var failure = await read.Should().ThrowAsync<HttpRequestException>();
        failure.Which.InnerException.Should().BeOfType<IOException>();
        Cdn.RequestCount.Should().Be(2);
    }

    [TestCase("GET")]
    [TestCase("HEAD")]
    public async Task ReviewMedia_ReturnsFileSizeWithoutReadingCdn_WhenRangeStartsPastEnd(string method)
    {
        await using var host = CreateApplication();
        var media = await PrepareReviewAsync(host.Services);
        using var request = new HttpRequestMessage(new HttpMethod(method), media.Url);
        request.Headers.Range = new RangeHeaderValue(media.SizeBytes, null);

        using var response = await Client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.RequestedRangeNotSatisfiable);
        response.Content.Headers.ContentRange!.ToString().Should().Be($"bytes */{media.SizeBytes}");
        if (request.Method == HttpMethod.Head)
            (await response.Content.ReadAsByteArrayAsync()).Should().BeEmpty();
        else
            await AssertProblemAsync(response, HttpStatusCode.RequestedRangeNotSatisfiable, "invalid_range");
        Cdn.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task Revoke_StopsBothSessionsAndDoesNotRestoreOldTickets_AfterNewGrant()
    {
        var account = await RegisterAsync();
        var id = account.Profile.UserId.ToString();
        await using var host = CreateApplication();
        using var other = host.CreateClient();
        using var login = await other.PostAsJsonAsync("/session", new Credentials { Email = account.Profile.Email, Password = Password });
        var token = (await login.Content.ReadFromJsonAsync<Session>())!.AccessToken;
        other.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        await host.Services.ChangeAdministratorAsync(["--recording-admin", "grant", id]);
        var grant = (await Client.GetFromJsonAsync<AdministratorAccess>(Access))!.GrantId!.Value;
        var trackId = await PublishAsync(host.Services);
        var regular = await PrepareAndActivateAsync();
        var first = await ListenAsync(Client, trackId);
        var second = await ListenAsync(other, trackId);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var watch = $"/admin/watch?grantId={grant}";
        await using var desktop = await Client.GetStreamAsync(watch, timeout.Token);
        await using var phone = await other.GetStreamAsync(watch, timeout.Token);
        var buffer = new byte[8];
        (await desktop.ReadAsync(buffer, timeout.Token)).Should().BePositive();
        (await phone.ReadAsync(buffer, timeout.Token)).Should().BePositive();

        await host.Services.ChangeAdministratorAsync(["--recording-admin", "revoke", id]);
        await desktop.CopyToAsync(Stream.Null, timeout.Token);
        await phone.CopyToAsync(Stream.Null, timeout.Token);
        await AssertRevokedAsync(Client, first.Url);
        await AssertRevokedAsync(other, second.Url);
        using var denied = await other.PostAsJsonAsync(Listen, new ReviewTrack(trackId));
        await host.Services.ChangeAdministratorAsync(["--recording-admin", "grant", id]);

        await AssertProblemAsync(denied, HttpStatusCode.Forbidden, "administrator_required");
        (await Client.GetFromJsonAsync<AdministratorAccess>(Access))!.GrantId.Should().NotBe(grant);
        await AssertRevokedAsync(Client, first.Url);
        await AssertRevokedAsync(other, second.Url);
        using var ordinary = await Client.SendAsync(new HttpRequestMessage(HttpMethod.Head, regular.Media.Url));
        ordinary.EnsureSuccessStatusCode();
        await ListenAsync(other, trackId);
    }

    [Test]
    public async Task Revoke_CancelsExistingCdnRequest_WhenTheRoleIsRemovedByAnotherHost()
    {
        var account = await RegisterAsync();
        await using var host = CreateApplication();
        var id = account.Profile.UserId.ToString();
        await host.Services.ChangeAdministratorAsync(["--recording-admin", "grant", id]);
        var trackId = await PublishAsync(host.Services);
        var media = await ListenAsync(Client, trackId);
        Cdn.PendingDownload = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var request = Client.GetAsync(media.Url, timeout.Token);
        var token = await Cdn.PendingDownload.Task.WaitAsync(timeout.Token);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = token.Register(() => cancelled.TrySetResult());

        await host.Services.ChangeAdministratorAsync(["--recording-admin", "revoke", id]);
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(4));

        token.IsCancellationRequested.Should().BeTrue();
        var finished = () => request.WaitAsync(timeout.Token);
        await finished.Should().ThrowAsync<OperationCanceledException>();
        timeout.IsCancellationRequested.Should().BeFalse();
    }

    [Test]
    public async Task Disconnect_StopsServiceAccess_WithoutUsingAnotherListenersConnection()
    {
        const string trackId = "ym:73455816";
        await ConnectAsync();
        var admin = await ConnectAsync();
        await using var host = CreateApplication();
        await host.Services.ChangeAdministratorAsync(["--recording-admin", "grant", admin.Profile.UserId.ToString()]);
        await PublishAsync(host.Services, trackId);
        var media = await ListenAsync(Client, trackId);

        using var disconnect = await Client.DeleteAsync(Connection);
        using var attempt = await Client.PostAsJsonAsync(Listen, new ReviewTrack(trackId));

        disconnect.EnsureSuccessStatusCode();
        await AssertRevokedAsync(Client, media.Url);
        await AssertProblemAsync(attempt, HttpStatusCode.UnprocessableEntity, "invalid_source");
        Resolver.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task Logout_InvalidatesServiceTicket_EvenWhileAdministratorGrantIsActive()
    {
        var admin = await RegisterAsync();
        await using var host = CreateApplication();
        await host.Services.ChangeAdministratorAsync(["--recording-admin", "grant", admin.Profile.UserId.ToString()]);
        var trackId = await PublishAsync(host.Services);
        var media = await ListenAsync(Client, trackId);

        using var logout = await Client.DeleteAsync("/session");

        logout.EnsureSuccessStatusCode();
        await AssertRevokedAsync(Client, media.Url);
    }

    [Test]
    public async Task Close_RejectsOldReviewTicket_AfterReopening()
    {
        var admin = await RegisterAsync();
        await using var host = CreateApplication();
        await host.Services.ChangeAdministratorAsync(["--recording-admin", "grant", admin.Profile.UserId.ToString()]);
        var trackId = await PublishAsync(host.Services);
        var media = await ListenAsync(Client, trackId);
        await using var scope = host.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<CatalogStore>();
        var versions = scope.ServiceProvider.GetRequiredService<AdministratorStore>();
        var version = await versions.RevisionAsync(trackId, CancellationToken.None);

        Clock.Now += TimeSpan.FromSeconds(1);
        await store.CloseAsync(trackId, Clock.Now, CancellationToken.None);
        (await versions.RevisionAsync(trackId, CancellationToken.None)).Should().BeNull();
        Clock.Now += TimeSpan.FromSeconds(1);
        await PublishAsync(host.Services, trackId);

        (await versions.RevisionAsync(trackId, CancellationToken.None)).Should().NotBe(version!.Value);
        await AssertRevokedAsync(Client, media.Url);
        await ListenAsync(Client, trackId);
    }

    private async Task<Media> PrepareReviewAsync(IServiceProvider services)
    {
        var account = await RegisterAsync();
        await services.ChangeAdministratorAsync(["--recording-admin", "grant", account.Profile.UserId.ToString()]);
        var trackId = await PublishAsync(services);

        return await ListenAsync(Client, trackId);
    }

    private async Task<string> PublishAsync(IServiceProvider services, string? trackId = null)
    {
        await using var scope = services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<CatalogStore>();
        trackId ??= Guid.NewGuid().ToString("N")[..11];
        var publication = new Publication(trackId, "Song", "Artist", "music", 180000, null, null, "audio", 0, false);

        await store.ObserveAsync([new Observation(publication, Clock.Now, true)], CancellationToken.None);

        return trackId;
    }

    private static async Task<Media> ListenAsync(HttpClient client, string trackId)
    {
        using var response = await client.PostAsJsonAsync(Listen, new ReviewTrack(trackId));
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<Media>())!;
    }

    private static async Task AssertRevokedAsync(HttpClient client, string url)
    {
        using var get = await client.GetAsync(url);
        using var head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, url));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue(42, 60);
        using var range = await client.SendAsync(request);

        await AssertProblemAsync(get, HttpStatusCode.Unauthorized, "invalid_ticket");
        await AssertProblemAsync(range, HttpStatusCode.Unauthorized, "invalid_ticket");
        head.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await head.Content.ReadAsByteArrayAsync()).Should().BeEmpty();
    }
}
