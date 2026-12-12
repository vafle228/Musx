using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Musx.Api.IntegrationTests.Fakes;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Infrastructure.Providers.YouTube;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Controllers;

[TestFixture]
public sealed class PrefixControllerTests : PlaybackFixture
{
    private const int PrefixBytes = 256 * 1024;
    private CdnReadGate gate = null!;

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        gate = new CdnReadGate();
        services.AddHttpClient(YouTubeAudioClient.ClientName).AddHttpMessageHandler(() => gate);
    }

    [Test]
    public async Task PreloadPrefix_RequiresAuthorization_WithoutPlayerSession()
    {
        var ready = await PreloadAsync();
        Client.DefaultRequestHeaders.Authorization = null;

        using var response = await WarmAsync(ready);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
        Cdn.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task PreloadPrefix_HidesCachedPrefix_FromAnotherSession()
    {
        var ready = await PreloadAsync();
        using var first = await WarmAsync(ready);
        first.EnsureSuccessStatusCode();
        StartNewSession();

        using var response = await WarmAsync(ready);

        await AssertProblemAsync(response, HttpStatusCode.NotFound, "not_found");
        Cdn.RequestCount.Should().Be(1);
    }

    [Test]
    public async Task PreloadPrefix_RejectsOrdinaryPreparation_WithoutReadingAudio()
    {
        var ready = await PrepareAsync();

        using var response = await WarmAsync(ready);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid");
        Cdn.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task PreloadPrefix_FetchesOnce_WhenRequestsSharePreparation()
    {
        var ready = await PreloadAsync();

        var results = await Task.WhenAll(WarmAsync(ready), WarmAsync(ready));

        using var first = results[0];
        using var second = results[1];
        first.StatusCode.Should().Be(HttpStatusCode.NoContent);
        second.StatusCode.Should().Be(HttpStatusCode.NoContent);
        Cdn.RequestCount.Should().Be(1);
        var queue = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        queue!.Revision.Should().Be(1);
    }

    [Test]
    public async Task GetMedia_ReusesBytesWithoutCallingCdn_WhenRangeFitsInPrefix()
    {
        var ready = await PreloadAsync();
        using var cached = await WarmAsync(ready);
        cached.EnsureSuccessStatusCode();
        Client.DefaultRequestHeaders.Authorization = null;
        Client.DefaultRequestHeaders.Range = new RangeHeaderValue(7, PrefixBytes - 1);

        using var response = await Client.GetAsync(ready.Media.Url + "&preload=true&prefixKiB=256");

        response.StatusCode.Should().Be(HttpStatusCode.PartialContent);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        bytes.Should().HaveCount(PrefixBytes - 7);
        bytes[0].Should().Be(7);
        bytes[^1].Should().Be(255);
        Cdn.RequestCount.Should().Be(1);
    }

    [Test]
    public async Task GetMedia_CombinesPrefixWithCdn_WhenRangeCrossesBoundary()
    {
        var ready = await PreloadAsync();
        using var cached = await WarmAsync(ready);
        cached.EnsureSuccessStatusCode();
        Client.DefaultRequestHeaders.Range = new RangeHeaderValue(PrefixBytes - 2, PrefixBytes + 2);

        var bytes = await Client.GetByteArrayAsync(ready.Media.Url);

        bytes.Should().Equal(254, 255, 0, 1, 2);
        Cdn.RequestCount.Should().Be(2);
    }

    [Test]
    public async Task PreloadPrefix_DiscardsPrefix_WhenPreparationIsActivated()
    {
        var ready = await PreloadAsync();
        using var cached = await WarmAsync(ready);
        cached.EnsureSuccessStatusCode();

        using var activation = await ActivateAsync(ready, 1);
        activation.EnsureSuccessStatusCode();

        using var response = await WarmAsync(ready);
        await AssertProblemAsync(response, HttpStatusCode.Conflict, "already_active");
        Client.DefaultRequestHeaders.Range = new RangeHeaderValue(0, 1);
        (await Client.GetByteArrayAsync(ready.Media.Url)).Should().Equal(0, 1);
        Cdn.RequestCount.Should().Be(2);
    }

    [Test]
    public async Task PreloadPrefix_InvalidatesAccess_WhenPreparationIsCancelled()
    {
        var ready = await PreloadAsync();
        using var cached = await WarmAsync(ready);
        cached.EnsureSuccessStatusCode();

        using var cancelled = await Client.DeleteAsync($"/preparations/{ready.PreparationId}");
        cancelled.EnsureSuccessStatusCode();

        using var response = await WarmAsync(ready);
        await AssertProblemAsync(response, HttpStatusCode.NotFound, "not_found");
        using var media = await Client.GetAsync(ready.Media.Url);
        await AssertProblemAsync(media, HttpStatusCode.Unauthorized, "invalid_ticket");
        Cdn.RequestCount.Should().Be(1);
    }

    [Test]
    public async Task PreloadPrefix_RejectsCachedEntry_AtExpirationTime()
    {
        var ready = await PreloadAsync();
        using var cached = await WarmAsync(ready);
        cached.EnsureSuccessStatusCode();
        Clock.Now = ready.ExpiresAt;

        using var response = await WarmAsync(ready);

        await AssertProblemAsync(response, HttpStatusCode.Gone, "expired");
        using var media = await Client.GetAsync(ready.Media.Url);
        await AssertProblemAsync(media, HttpStatusCode.Unauthorized, "invalid_ticket");
        Cdn.RequestCount.Should().Be(1);
    }

    [Test]
    public async Task PreloadPrefix_RechecksTicket_WhenItExpiresWhileReading()
    {
        var ready = await PreloadAsync();
        Cdn.OnRequest = () => Clock.Now = ready.ExpiresAt;

        using var response = await WarmAsync(ready);

        await AssertProblemAsync(response, HttpStatusCode.Gone, "expired");
        Cdn.RequestCount.Should().Be(1);
    }

    [Test]
    public async Task PreloadPrefix_StopsCdnRead_WhenTicketIsCancelledDuringTransfer()
    {
        var ready = await PreloadAsync();
        gate.BlockNext(1);
        var pending = WarmAsync(ready);
        await gate.WaitUntilBlockedAsync();

        using var cancelled = await Client.DeleteAsync($"/preparations/{ready.PreparationId}");
        cancelled.EnsureSuccessStatusCode();

        using var response = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        await AssertProblemAsync(response, HttpStatusCode.NotFound, "not_found");
        Cdn.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task PreloadPrefix_RejectsNewReads_WhenCacheHasSixteenMiB()
    {
        const int capacity = 64;
        await PrepareAndActivateAsync();
        var queue = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        var entry = queue!.Upcoming[0];
        for (var i = 0; i < capacity; i++)
        {
            var ready = await PrepareEntryAsync(entry);
            using var cached = await WarmAsync(ready);
            cached.EnsureSuccessStatusCode();
        }

        var extra = await PrepareEntryAsync(entry);
        using var response = await WarmAsync(extra);

        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "busy");
        Cdn.RequestCount.Should().Be(capacity);
    }

    [Test]
    public async Task PreloadPrefix_PrioritizesPlayback_WhenBothBackgroundSlotsAreBusy()
    {
        var first = await PreloadAsync();
        var queue = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        var second = await PrepareEntryAsync(queue!.Upcoming[1]);
        var third = await PrepareEntryAsync(queue.Upcoming[2]);
        gate.BlockNext(2);
        var one = WarmAsync(first);
        var two = WarmAsync(second);
        await gate.WaitUntilBlockedAsync();

        try
        {
            using var busy = await WarmAsync(third).WaitAsync(TimeSpan.FromSeconds(5));
            using var request = new HttpRequestMessage(HttpMethod.Get, first.Media.Url);
            request.Headers.Range = new RangeHeaderValue(0, 1);
            using var media = await Client.SendAsync(request).WaitAsync(TimeSpan.FromSeconds(5));

            await AssertProblemAsync(busy, HttpStatusCode.ServiceUnavailable, "busy");
            (await media.Content.ReadAsByteArrayAsync()).Should().Equal(0, 1);
            Cdn.RequestCount.Should().Be(1);
        }
        finally
        {
            gate.Release();
        }

        using var finishedFirst = await one;
        using var finishedSecond = await two;
        finishedFirst.EnsureSuccessStatusCode();
        finishedSecond.EnsureSuccessStatusCode();
    }

    [Test]
    public async Task PreloadPrefix_AllowsRetry_WhenCdnTruncatesFirstAttempt()
    {
        var ready = await PreloadAsync();
        Cdn.TruncateOnRequest = 1;

        using var failed = await WarmAsync(ready);
        using var retry = await WarmAsync(ready);

        await AssertProblemAsync(failed, HttpStatusCode.ServiceUnavailable, "media_unavailable");
        retry.StatusCode.Should().Be(HttpStatusCode.NoContent);
        Cdn.RequestCount.Should().Be(2);
    }

    private async Task<Preparation> PreloadAsync()
    {
        await PrepareAndActivateAsync();
        var queue = await Client.GetFromJsonAsync<PlaybackQueue>("/queue");
        return await PrepareEntryAsync(queue!.Upcoming[0]);
    }

    private async Task<Preparation> PrepareEntryAsync(Entry entry)
    {
        var request = new PrepareRequest(new Target("entry", EntryId: entry.EntryId), Preload: true);

        using var response = await Client.PostAsJsonAsync("/preparations", request);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Preparation>())!;
    }

    private Task<HttpResponseMessage> WarmAsync(Preparation ready) =>
        Client.PostAsync($"/preparations/{ready.PreparationId}/prefix", null);
}
