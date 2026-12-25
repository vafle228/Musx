using System.Net.Http.Json;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Responses;
using Musx.Api.Services;
using Musx.Api.Services.Interfaces;
using Musx.Infrastructure.Providers.YouTube.Models;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Catalog;

public sealed class CatalogDiscoveryTests : AccountFixture
{
    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IMusicCatalog>(provider => provider.GetRequiredService<MusicCatalog>());
    }

    [Test]
    public async Task SearchAsync_SharesOnlyPublicMusic_WhenOtherListenerSearchesWithoutProviderResults()
    {
        var query = Guid.NewGuid().ToString("N");
        var results = Enumerable.Range(1, 20).Select(index => new YouTubeSearchResult(
            Guid.NewGuid().ToString("N")[..11], $"{query} {index}", "Канал", TimeSpan.FromMinutes(3), "music"))
            .ToArray();
        await RegisterAsync();
        Search.Results =
        [
            .. results,
            new("X" + query[..10], query + " uncertain", "Канал", TimeSpan.FromMinutes(3), "uncertain"),
            new("Y" + query[..10], query + " private", "Канал", TimeSpan.FromMinutes(3), "music", false)
        ];
        using var initial = await Client.PostAsJsonAsync("/search", new { query });
        initial.EnsureSuccessStatusCode();
        Search.Results = [];
        StartNewSession();
        await RegisterAsync();

        var page = await WaitForCatalogAsync(query);

        page.Items.Select(track => track.TrackId).Should().BeEquivalentTo(results.Select(track => track.VideoId));
        page.Items.Should().OnlyContain(track => !track.Liked);
        Resolver.RequestCount.Should().Be(0);
    }

    private async Task<SearchPage> WaitForCatalogAsync(string query)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            using var response = await Client.PostAsJsonAsync("/search", new { query, limit = 100 }, deadline.Token);
            response.EnsureSuccessStatusCode();
            var page = await response.Content.ReadFromJsonAsync<SearchPage>(deadline.Token);
            if (page!.Items.Length >= 20)
                return page;

            await Task.Delay(50, deadline.Token);
        }
    }
}
