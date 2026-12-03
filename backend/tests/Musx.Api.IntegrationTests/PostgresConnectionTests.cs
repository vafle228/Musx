using Microsoft.Extensions.Configuration;
using Musx.Infrastructure.Persistence;
using Npgsql;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests;

public class PostgresConnectionTests
{
    [Test]
    public void PostgresPasswordRoundTripsThroughTheConnectionString()
    {
        const string password = "quoted\";test' only";
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["POSTGRES_PASSWORD"] = password }).Build();

        var settings = new NpgsqlConnectionStringBuilder(PostgresConnection.FromConfiguration(configuration));
        Assert.That(settings.Password, Is.EqualTo(password));
    }

    [Test]
    public void ExplicitConnectionStringTakesPrecedenceOverIndividualSettings()
    {
        const string connectionString = "Host=external;Database=other";
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:Musx"] = connectionString,
                ["POSTGRES_PORT"] = "unused"
            }).Build();

        Assert.That(PostgresConnection.FromConfiguration(configuration), Is.EqualTo(connectionString));
    }
}
