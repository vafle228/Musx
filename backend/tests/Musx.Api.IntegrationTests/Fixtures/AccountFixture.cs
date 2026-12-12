using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Infrastructure.Persistence;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Fixtures;

public abstract class AccountFixture : PlaybackFixture
{
    protected const string Password = "MusX-test-2026";

    private readonly string? connection = Environment.GetEnvironmentVariable("MUSX_TEST_POSTGRES");

    [OneTimeSetUp]
    public async Task MigrateAsync()
    {
        if (string.IsNullOrWhiteSpace(connection))
            Assert.Ignore("Для проверки аккаунтов нужна отдельная БД в MUSX_TEST_POSTGRES.");

        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).Options;
        await using var database = new AppDbContext(options);
        await database.Database.MigrateAsync();
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddDbContext<AppDbContext>(options => options.UseNpgsql(connection));
    }

    protected async Task<Session> RegisterAsync()
    {
        var registration = new Registration
        {
            Name = "Слушатель",
            Email = $"{Guid.NewGuid():N}@example.com",
            Password = Password
        };

        using var response = await Client.PostAsJsonAsync("/accounts", registration);
        response.EnsureSuccessStatusCode();

        var session = (await response.Content.ReadFromJsonAsync<Session>())!;
        Authenticate(session.AccessToken);

        return session;
    }

    protected void Authenticate(string token) =>
        Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
}
