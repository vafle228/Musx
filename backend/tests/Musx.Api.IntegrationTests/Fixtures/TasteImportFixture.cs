using System.Net.Http.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Musx.Api.IntegrationTests.Fakes;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Api.Settings;
using Musx.Infrastructure.Providers.Yandex.Interfaces;
using Musx.Infrastructure.Providers.Yandex.Models;

namespace Musx.Api.IntegrationTests.Fixtures;

public abstract class TasteImportFixture : AccountFixture
{
    protected const string Path = "/imports/yandex";
    protected const string Connection = "/connections/yandex";
    protected static readonly TasteImportRequest All = new(true, true, true, true);
    protected static readonly YandexTrack One = Song("42");
    protected static readonly YandexTrack Two = Song("57");

    protected FakeYandexMusic Music { get; private set; } = null!;

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        var login = new FakeYandexAuthorization();
        Music = login.Music;
        services.Configure<MemoryCacheOptions>(options => options.Clock = Clock);
        services.AddSingleton<IYandexAuthorization>(login);
        services.Configure<YandexSettings>(options => options.Enabled = true);
    }

    protected async Task<Session> ConnectAsync()
    {
        var session = await RegisterAsync();
        using var start = await Client.PostAsync(Connection, null);
        start.EnsureSuccessStatusCode();
        var code = (await start.Content.ReadFromJsonAsync<DeviceLogin>())!;
        Clock.Now += TimeSpan.FromSeconds(6);
        using var response = await Client.PostAsJsonAsync(Connection + "/confirm", new ConfirmConnection(code.ConnectionId));
        response.EnsureSuccessStatusCode();
        (await response.Content.ReadFromJsonAsync<YandexConnection>())!.Connected.Should().BeTrue();

        return session;
    }

    protected async Task<TasteImportResult> ImportAsync(object request)
    {
        using var response = await Client.PostAsJsonAsync(Path, request);
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<TasteImportResult>())!;
    }

    protected void SetPages()
    {
        Music.ImportPages["likes"] = new YandexImportPage([Item(One)]);
        Music.ImportPages["playlists"] = new YandexImportPage([new("7:1", "Плейлист", [Two, One])]);
        Music.ImportPages["albums"] = new YandexImportPage([new("8", "Альбом", [One, Two])]);
        Music.ImportPages["history"] = new YandexImportPage([new("day:42", "", [One], Clock.Now.AddDays(-1))]);
    }

    protected static YandexImportPage Album(int unavailable, params string[] ids) =>
        new([new("8", "Лето", ids.Select(Song).ToArray())], unavailable);

    protected async Task ImportAlbumAsync()
    {
        await ConnectAsync();
        Music.ImportPages["albums"] = Album(0, One.Id, Two.Id);
        await ImportAsync(new { albums = true });
    }

    protected async Task<TasteImportResult> ImportAndRemoveLikeAsync()
    {
        await ConnectAsync();
        Music.ImportPages["likes"] = new YandexImportPage([Item(One), Item(Two)]);
        using var like = await Client.PutAsync("/collection/likes/ym:57", null);
        like.EnsureSuccessStatusCode();
        var first = await ImportAsync(new { likes = true });
        using var remove = await Client.DeleteAsync("/collection/likes/ym:42");
        remove.EnsureSuccessStatusCode();

        return first;
    }

    protected async Task ImportAndEditPlaylistAsync()
    {
        await ConnectAsync();
        Music.ImportPages["playlists"] = new YandexImportPage([new("7:1", "Спорт", [One, Two])]);
        await ImportAsync(new { playlists = true });
        var id = (await CollectionAsync()).Playlists.Single().Id;
        var path = $"/collection/playlists/{id}";
        using var rename = await Client.PatchAsJsonAsync(path, new { name = "Пробежка" });
        using var remove = await Client.DeleteAsync(path + "/tracks/ym:42");
        using var add = await Client.PutAsync(path + "/tracks/ym:12", null);
        rename.EnsureSuccessStatusCode();
        remove.EnsureSuccessStatusCode();
        add.EnsureSuccessStatusCode();
        Music.ImportPages["playlists"] = new YandexImportPage([new("7:1", "Спорт", [One, Two, Song("99")])]);
    }

    protected async Task<CollectionSnapshot> CollectionAsync() =>
        (await Client.GetFromJsonAsync<CollectionSnapshot>("/collection"))!;

    protected static YandexImportItem Item(YandexTrack track) => new(track.Id, track.Title, [track]);

    private static YandexTrack Song(string id) =>
        new(id, "Песня " + id, "Артист " + id, TimeSpan.FromMinutes(3), null);
}
