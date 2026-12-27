using System.Net.Http.Json;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Responses;
using Musx.Api.Services;
using Musx.Api.Services.Interfaces;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Persistence.Catalog;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Catalog;

public sealed class CatalogVersionTests : TasteImportFixture
{
    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IMusicCatalog>(provider => provider.GetRequiredService<MusicCatalog>());
    }

    [Test]
    public async Task SearchAsync_KeepsConfirmedCopiesTogether_WhenYandexReturnsTheStoredVersion()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable("MUSX_TEST_POSTGRES")).Options;
        await using var database = new AppDbContext(options);
        // Прогреваем два соединения для одновременного чтения снимка и фоновой записи карточки.
        // На localhost холодное подключение через IPv6 может исчерпать таймаут каталога.
        await database.Database.OpenConnectionAsync();
        await ConnectAsync();
        await database.Database.CloseConnectionAsync();

        var query = Guid.NewGuid().ToString("N");
        var id = Random.Shared.Next(100000, int.MaxValue).ToString();
        var card = new Publication("ym:" + id, query + " (Remix)", "Mira", "music", 120000, null, null,
            "audio", 0, false, Version: "Remix");
        var copy = card with { TrackId = query[..11], Version = null };
        var store = new CatalogStore(database);
        await store.ObserveAsync([new(card, Clock.Now, true), new(copy, Clock.Now, true)], default);
        PairDecision[] pairs = [new(copy.TrackId, card.TrackId, "same", Clock.Now, "Один ремикс", "test")];
        await using var stream = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(pairs));
        await new DecisionImporter(database, store).ImportAsync(stream, default);
        Music.SearchResults = [new(id, card.Title, card.Artist, TimeSpan.FromMinutes(2), null, new("Remix", [], []))];

        using var response = await Client.PostAsJsonAsync("/search", new { query, preferredProvider = "yandex" });
        response.EnsureSuccessStatusCode();
        var page = await response.Content.ReadFromJsonAsync<SearchPage>();

        page!.Items.Should().ContainSingle().Which.TrackId.Should().Be(card.TrackId);
        page.Confirmed.Should().Equal(card.TrackId);
        page.Variants![card.TrackId].Should().ContainSingle().Which.TrackId.Should().Be(copy.TrackId);
    }
}
