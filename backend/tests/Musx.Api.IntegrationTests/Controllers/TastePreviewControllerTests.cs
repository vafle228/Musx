using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Musx.Api.IntegrationTests.Fakes;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Api.Settings;
using Musx.Core.Playback;
using Musx.Infrastructure.Providers.Yandex.Interfaces;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class TastePreviewControllerTests : AccountFixture
{
    private const string Path = "/taste/preview";
    private const string StarterId = "jPQ2TD7DK1w";
    private const string ResultId = "exampleid01";
    private const string YandexPath = "/connections/yandex";

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.Configure<MemoryCacheOptions>(options => options.Clock = Clock);
        services.AddSingleton<IYandexAuthorization, FakeYandexAuthorization>();
        services.Configure<YandexSettings>(options => options.Enabled = true);
    }

    [Test]
    public async Task Preview_PlaysAnIndependentRange_WithoutChangingThePlayingQueueOrTaste()
    {
        await RegisterAsync();
        var playing = await PrepareAndActivateAsync();
        var queue = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        var taste = await Client.GetFromJsonAsync<TasteState>("/taste");

        using var response = await Client.PostAsJsonAsync(Path, new { trackId = StarterId });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var preview = await response.Content.ReadFromJsonAsync<JsonElement>();
        var url = preview.GetProperty("url").GetString()!;
        using var get = new HttpRequestMessage(HttpMethod.Get, url);
        get.Headers.Range = new RangeHeaderValue(10, 19);
        using var range = await Client.SendAsync(get);
        using var head = await Client.SendAsync(new HttpRequestMessage(HttpMethod.Head, playing.Media.Url));

        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        preview.EnumerateObject().Select(field => field.Name)
            .Should().BeEquivalentTo("url", "startSeconds", "durationSeconds");
        preview.GetProperty("startSeconds").GetDouble().Should().Be(30);
        preview.GetProperty("durationSeconds").GetDouble().Should().Be(15);
        url.Should().Contain("/media/").And.Contain("?ticket=").And.NotContain("googlevideo");
        Resolver.VideoId.Should().Be(StarterId);
        range.StatusCode.Should().Be(HttpStatusCode.PartialContent);
        range.Content.Headers.ContentLength.Should().Be(10);
        range.Content.Headers.ContentType!.MediaType.Should().Be("audio/mp4");
        (await Client.GetFromJsonAsync<PlaybackQueue>("/queue")).Should().BeEquivalentTo(queue);
        (await Client.GetFromJsonAsync<TasteState>("/taste")).Should().BeEquivalentTo(taste);
        (await Client.GetFromJsonAsync<HistoryPage>("/history"))!.Items.Should().BeEmpty();
        head.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Test]
    public async Task Preview_PreservesThePublicMediaPath_BehindTheWebProxy()
    {
        await RegisterAsync();
        Client.DefaultRequestHeaders.Add("X-Forwarded-Prefix", "/api");

        var preview = await PreviewAsync(StarterId);

        new Uri(preview.Url).AbsolutePath.Should().StartWith("/api/media/");
    }

    [Test]
    public async Task Preview_CannotActivateOrRecordHistory_EvenWithTheMediaId()
    {
        await RegisterAsync();
        var preview = await PreviewAsync(StarterId);
        var mediaId = new Uri(preview.Url).Segments.Last();
        var sample = new PlaySample(0, StarterId, $"yt_{StarterId}", Clock.Now, 1000, 1000);

        using var activate = await Client.PutAsJsonAsync("/queue/current?revision=0", new Activation(mediaId));
        using var recorded = await Client.PutAsJsonAsync($"/history/{Guid.NewGuid()}", sample);

        await AssertProblemAsync(activate, HttpStatusCode.NotFound, "not_found");
        await AssertProblemAsync(recorded, HttpStatusCode.NotFound, "not_found");
        (await Client.GetFromJsonAsync<PlaybackQueue>("/queue"))!.Revision.Should().Be(0);
    }

    [Test]
    public async Task Preview_RequiresAnAccount_EvenForAStarterTrack()
    {
        using var response = await Client.PostAsJsonAsync(Path, new { trackId = StarterId });

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
        Resolver.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task Preview_RejectsAUrl_BeforeRequestingAudio()
    {
        await RegisterAsync();

        using var response = await Client.PostAsJsonAsync(Path, new { trackId = "https://example.org/" });

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
        Resolver.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task Preview_OnlyResolvesFreshSearchResults_ForTheAccountThatFoundThem()
    {
        var first = await RegisterAsync();
        await SearchAsync();
        await RegisterAsync();

        using var other = await Client.PostAsJsonAsync(Path, new { trackId = ResultId });
        Authenticate(first.AccessToken);
        await PreviewAsync(ResultId);
        Clock.Now += TimeSpan.FromMinutes(31);
        using var expired = await Client.PostAsJsonAsync(Path, new { trackId = ResultId });

        await AssertProblemAsync(other, HttpStatusCode.UnprocessableEntity, "expired");
        await AssertProblemAsync(expired, HttpStatusCode.UnprocessableEntity, "expired");
        Resolver.RequestCount.Should().Be(1);
        Resolver.VideoId.Should().Be(ResultId);
    }

    [Test]
    public async Task Preview_UsesSavedExamplesAnswersAndCurrentCard_AfterTheSearchCacheExpires()
    {
        await RegisterAsync();
        await SearchAsync();
        await ChangeAsync(new { revision = 0, action = "toggle", kind = "track", trackId = ResultId });
        await ChangeAsync(new { revision = 1, action = "finish" });
        await ChangeAsync(new { revision = 2, action = "toggle", kind = "track", trackId = ResultId });
        await ChangeAsync(new { revision = 3, action = "toggle", kind = "track", trackId = StarterId });
        Search.Results =
        [
            new("exampleid02", "Spring", "Artist", TimeSpan.FromMinutes(2), TrackKinds.Music),
            new("exampleid03", "Summer", "Artist", TimeSpan.FromMinutes(2), TrackKinds.Music)
        ];
        await ChangeAsync(new { revision = 4, action = "cards" });
        var state = await ChangeAsync(new { revision = 5, action = "answer", answer = "less_similar" });
        Clock.Now += TimeSpan.FromMinutes(31);

        await PreviewAsync(ResultId);
        await PreviewAsync(state.Draft!.Answers.Single().Track.TrackId);
        await PreviewAsync(state.Draft.Current!.TrackId);

        Resolver.RequestCount.Should().Be(3);
        Resolver.VideoId.Should().Be(state.Draft.Current.TrackId);
        (await Client.GetFromJsonAsync<TasteState>("/taste")).Should().BeEquivalentTo(state);
    }

    [Test]
    public async Task Preview_ExpiresAfterFiveMinutes_AndCanBeRequestedAgain()
    {
        await RegisterAsync();
        var preview = await PreviewAsync(StarterId);
        Clock.Now += TimeSpan.FromMinutes(5);

        using var expired = await Client.GetAsync(preview.Url);
        var another = await PreviewAsync(StarterId);

        await AssertProblemAsync(expired, HttpStatusCode.Unauthorized, "invalid_ticket");
        another.Url.Should().NotBe(preview.Url);
    }

    [Test]
    public async Task Preview_RevokesTheYandexTicket_WhenTheListenerDisconnects()
    {
        await RegisterAsync();
        using var login = await Client.PostAsync(YandexPath, null);
        var code = await login.Content.ReadFromJsonAsync<DeviceLogin>();
        Clock.Now += TimeSpan.FromSeconds(6);
        using var connected = await Client.PostAsJsonAsync(YandexPath + "/confirm", new ConfirmConnection(code!.ConnectionId));
        connected.EnsureSuccessStatusCode();
        using var search = await Client.PostAsJsonAsync("/taste/search", new { query = "Исполнитель" });
        search.EnsureSuccessStatusCode();

        var preview = await PreviewAsync("ym:42");
        using var media = await Client.SendAsync(new HttpRequestMessage(HttpMethod.Head, preview.Url));
        using var disconnect = await Client.DeleteAsync(YandexPath);
        disconnect.EnsureSuccessStatusCode();
        using var revoked = await Client.GetAsync(preview.Url);
        using var retry = await Client.PostAsJsonAsync(Path, new { trackId = "ym:42" });

        preview.StartSeconds.Should().Be(126);
        preview.Url.Should().NotContain("secret");
        media.Content.Headers.ContentType!.MediaType.Should().Be("audio/mpeg");
        await AssertProblemAsync(revoked, HttpStatusCode.Unauthorized, "invalid_ticket");
        await AssertProblemAsync(retry, HttpStatusCode.UnprocessableEntity, "invalid_source");
        Resolver.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task Preview_CancelsTheResolver_WhenTheListenerLeavesTheCard()
    {
        await RegisterAsync();
        Resolver.Pending = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        var pending = Client.PostAsJsonAsync(Path, new { trackId = StarterId }, cancellation.Token);
        var token = await Resolver.Pending.Task.WaitAsync(TimeSpan.FromSeconds(5));

        cancellation.Cancel();

        var request = () => pending.WaitAsync(TimeSpan.FromSeconds(5));
        await request.Should().ThrowAsync<OperationCanceledException>();
        token.IsCancellationRequested.Should().BeTrue();
    }

    [Test]
    public async Task Preview_UsesThePlaybackLimiter_WhenAllSlotsAreTaken()
    {
        await RegisterAsync();
        using var slots = Limiter.AttemptAcquire(4);

        using var response = await Client.PostAsJsonAsync(Path, new { trackId = StarterId });

        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "busy");
        Resolver.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task Preview_ReleasesThePlaybackSlot_WhenTheSourceTimesOut()
    {
        await RegisterAsync();
        Resolver.Failure = new OperationCanceledException("private source details");

        using var response = await Client.PostAsJsonAsync(Path, new { trackId = StarterId });

        var problem = await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "timeout");
        problem.GetRawText().Should().NotContain("private source details");
        using var slots = Limiter.AttemptAcquire(4);
        slots.IsAcquired.Should().BeTrue();
    }

    private async Task<TastePreview> PreviewAsync(string trackId)
    {
        using var response = await Client.PostAsJsonAsync(Path, new { trackId });
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<TastePreview>())!;
    }

    private async Task SearchAsync()
    {
        Search.Results = [new(ResultId, "Autumn", "Artist", TimeSpan.FromMinutes(2), TrackKinds.Music)];
        using var search = await Client.PostAsJsonAsync("/taste/search", new { query = "Autumn" });
        search.EnsureSuccessStatusCode();
    }

    private async Task<TasteState> ChangeAsync(object change)
    {
        using var response = await Client.PutAsJsonAsync("/taste", change);
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<TasteState>())!;
    }
}
