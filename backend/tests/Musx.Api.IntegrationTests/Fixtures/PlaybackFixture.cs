using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.RateLimiting;
using AwesomeAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Musx.Api.IntegrationTests.Fakes;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Api.Services;
using Musx.Api.Services.Interfaces;
using Musx.Infrastructure.Providers;
using Musx.Infrastructure.Providers.YouTube.Interfaces;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Fixtures;

public abstract class PlaybackFixture
{
    protected const string VideoId = "11aucq-07hU";

    private WebApplicationFactory<Program> application = null!;

    protected HttpClient Client { get; private set; } = null!;
    protected ConcurrencyLimiter Limiter => application.Services.GetRequiredService<ConcurrencyLimiter>();
    protected ConcurrencyLimiter PreloadLimiter =>
        application.Services.GetRequiredKeyedService<ConcurrencyLimiter>(PreparationService.PreloadLimiterKey);
    protected ConcurrencyLimiter SearchLimiter =>
        application.Services.GetRequiredKeyedService<ConcurrencyLimiter>(SearchService.LimiterKey);
    protected PartitionedRateLimiter<string> AccountLimiter =>
        application.Services.GetRequiredService<PartitionedRateLimiter<string>>();
    protected PartitionedRateLimiter<string> ResetMailLimiter =>
        application.Services.GetRequiredKeyedService<PartitionedRateLimiter<string>>(PasswordResetQueue.LimiterKey);
    protected PlaybackClock Clock { get; private set; } = null!;
    protected FakeCdnHandler Cdn { get; private set; } = null!;
    protected FakeYouTubeResolver Resolver { get; private set; } = null!;
    protected FakeYouTubeSearch Search { get; private set; } = null!;
    protected FakeMusicCatalog Catalog { get; private set; } = null!;

    [SetUp]
    public void Start()
    {
        Clock = new PlaybackClock();
        Cdn = new FakeCdnHandler();
        Resolver = new FakeYouTubeResolver(Clock, Cdn);
        Search = new FakeYouTubeSearch();
        Catalog = new FakeMusicCatalog();

        application = CreateApplication();
        Client = application.CreateClient();
        StartNewSession();
    }

    protected WebApplicationFactory<Program> CreateApplication() =>
        new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.ConfigureServices(ConfigureServices));

    protected HttpClient CreateClientWithSameSession(WebApplicationFactory<Program> host)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = Client.DefaultRequestHeaders.Authorization;

        return client;
    }

    [TearDown]
    public async Task StopAsync()
    {
        Client.Dispose();
        await application.DisposeAsync();
        Cdn.Dispose();
    }

    protected void StartNewSession()
    {
        var sessionId = Guid.NewGuid().ToString("N");
        Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", sessionId);
    }

    protected async Task<Preparation> PrepareAsync()
    {
        var request = new PrepareRequest(new Target("track", VideoId));
        using var response = await Client.PostAsJsonAsync("/preparations", request);
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<Preparation>())!;
    }

    protected async Task<Preparation> PrepareDownloadAsync()
    {
        var request = new PrepareRequest(new Target("download", VideoId), "yt_" + VideoId);
        using var response = await Client.PostAsJsonAsync("/preparations", request);
        response.StatusCode.Should().Be(HttpStatusCode.Created);

        return (await response.Content.ReadFromJsonAsync<Preparation>())!;
    }

    protected Task<HttpResponseMessage> ActivateAsync(Preparation preparation, long revision) =>
        Client.PutAsJsonAsync($"/queue/current?revision={revision}", new Activation(preparation.PreparationId));

    protected async Task<Preparation> PrepareAndActivateAsync()
    {
        var preparation = await PrepareAsync();
        using var response = await ActivateAsync(preparation, 0);
        response.EnsureSuccessStatusCode();

        return preparation;
    }

    protected static async Task<JsonElement> AssertProblemAsync(
        HttpResponseMessage response,
        HttpStatusCode status,
        string code)
    {
        response.StatusCode.Should().Be(status);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");

        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("status").GetInt32().Should().Be((int)status);
        problem.GetProperty("code").GetString().Should().Be(code);

        return problem;
    }

    protected virtual void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<TimeProvider>(Clock);
        services.AddSingleton<IYouTubeResolver>(Resolver);
        services.AddSingleton<IYouTubeSearch>(Search);
        services.AddSingleton<IMusicCatalog>(Catalog);
        services.AddHttpClient(AudioStreamClient.ClientName).ConfigurePrimaryHttpMessageHandler(() => Cdn);
    }
}
