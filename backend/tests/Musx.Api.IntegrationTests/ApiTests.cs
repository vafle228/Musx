using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Musx.Infrastructure.Persistence;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests;

public class ApiTests
{
    [Test]
    public async Task HealthRespondsWithoutAnActiveDatabaseConnection()
    {
        await using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/health");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.That(payload.RootElement.GetProperty("status").GetString(), Is.EqualTo("ok"));
    }

    [Test]
    public async Task OpenApiDescribesTheHealthEndpoint()
    {
        await using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var health = document.RootElement.GetProperty("paths").GetProperty("/health").GetProperty("get");

        Assert.That(health.GetProperty("operationId").GetString(), Is.EqualTo("GetHealth"));
        Assert.That(health.GetProperty("responses").TryGetProperty("200", out _), Is.True);
    }

    [Test]
    public async Task InitialMigrationStillMatchesTheRegisteredPostgresModel()
    {
        await using var factory = new WebApplicationFactory<Program>();
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>().Database;

        Assert.That(database.GetMigrations(), Does.Contain("20250727140051_Initial"));
        Assert.That(database.HasPendingModelChanges(), Is.False);
    }
}
