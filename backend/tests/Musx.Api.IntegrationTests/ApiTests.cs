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
    public async Task GetOpenApi_DescribesSearchRequest_WithSessionAndOptionalLimit()
    {
        // Arrange
        await using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();

        // Act
        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var search = document.RootElement.GetProperty("paths").GetProperty("/search").GetProperty("post");
        var schema = document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("SearchRequest");

        // Assert
        search.GetProperty("operationId").GetString().Should().Be("Search");
        search.GetProperty("security")[0].TryGetProperty("playerSession", out _).Should().BeTrue();
        schema.GetProperty("required").EnumerateArray().Select(item => item.GetString()).Should().Equal("query");
        var properties = schema.GetProperty("properties");
        properties.GetProperty("query").GetProperty("maxLength").GetInt32().Should().Be(2048);
        var limit = properties.GetProperty("limit");
        limit.GetProperty("default").GetInt32().Should().Be(20);
        limit.GetProperty("minimum").GetInt32().Should().Be(1);
        limit.GetProperty("maximum").GetInt32().Should().Be(100);
    }

    [Test]
    public async Task GetOpenApi_DescribesPartialProfileUpdate_WithNullableAvatarOnly()
    {
        await using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();

        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var schema = document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("ProfileChange");
        var fields = schema.GetProperty("properties");

        schema.GetProperty("minProperties").GetInt32().Should().Be(1);
        schema.TryGetProperty("required", out _).Should().BeFalse();
        fields.GetProperty("name").GetProperty("type").GetString().Should().Be("string");
        fields.GetProperty("avatar").GetProperty("type").EnumerateArray()
            .Select(type => type.GetString()).Should().BeEquivalentTo("string", "null");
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
