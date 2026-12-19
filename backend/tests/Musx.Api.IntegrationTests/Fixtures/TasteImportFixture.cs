using System.Net.Http.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Musx.Api.IntegrationTests.Fakes;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Api.Settings;
using Musx.Infrastructure.Providers.Yandex.Interfaces;

namespace Musx.Api.IntegrationTests.Fixtures;

public abstract class TasteImportFixture : AccountFixture
{
    protected const string Path = "/imports/yandex";
    protected const string Connection = "/connections/yandex";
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
}
