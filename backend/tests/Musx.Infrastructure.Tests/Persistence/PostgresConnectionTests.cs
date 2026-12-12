using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Musx.Infrastructure.Persistence;
using Npgsql;
using NUnit.Framework;

namespace Musx.Infrastructure.Tests.Persistence;

public class PostgresConnectionTests
{
    [Test]
    public void FromConfiguration_PreservesPassword_WhenItContainsQuotesAndSeparators()
    {
        // Arrange
        const string password = "quoted\";test' only";
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["POSTGRES_PASSWORD"] = password }).Build();

        // Act
        var connectionString = PostgresConnection.FromConfiguration(configuration);

        // Assert
        new NpgsqlConnectionStringBuilder(connectionString).Password.Should().Be(password);
    }

    [Test]
    public void FromConfiguration_PrefersExplicitConnectionString_WhenIndividualSettingsExist()
    {
        // Arrange
        const string connectionString = "Host=external;Database=other";
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:Musx"] = connectionString,
                ["POSTGRES_PORT"] = "unused"
            }).Build();

        // Act
        var result = PostgresConnection.FromConfiguration(configuration);

        // Assert
        result.Should().Be(connectionString);
    }
}
