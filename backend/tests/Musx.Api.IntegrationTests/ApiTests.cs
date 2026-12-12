using System.Net;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Musx.Infrastructure.Persistence;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests;

public class ApiTests
{
    [Test]
    public async Task GetHealth_ReturnsOk_WithoutDatabaseConnection()
    {
        // Arrange
        await using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();

        // Act
        using var response = await client.GetAsync("/health");
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        payload.RootElement.GetProperty("status").GetString().Should().Be("ok");
    }

    [Test]
    public async Task GetOpenApi_DescribesHealthEndpoint_InVersionOne()
    {
        // Arrange
        await using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();

        // Act
        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var health = document.RootElement.GetProperty("paths").GetProperty("/health").GetProperty("get");

        // Assert
        health.GetProperty("operationId").GetString().Should().Be("GetHealth");
        health.GetProperty("responses").TryGetProperty("200", out _).Should().BeTrue();
    }

    [Test]
    public async Task CheckMigrations_MatchesCurrentModel_WithRegisteredPostgresContext()
    {
        // Arrange
        await using var factory = new WebApplicationFactory<Program>();
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>().Database;

        // Act
        var migrations = database.GetMigrations();
        var hasPendingChanges = database.HasPendingModelChanges();

        // Assert
        migrations.Should().Contain("20250727140051_Initial");
        hasPendingChanges.Should().BeFalse();
    }
}
