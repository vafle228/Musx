using System.Globalization;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Musx.Infrastructure.Persistence;

public static class PostgresConnection
{
    public static string FromConfiguration(IConfiguration configuration)
    {
        if (configuration.GetConnectionString("Musx") is { Length: > 0 } connectionString)
        {
            return connectionString;
        }

        return new NpgsqlConnectionStringBuilder
        {
            Host = configuration["POSTGRES_HOST"] ?? "localhost",
            Port = int.Parse(configuration["POSTGRES_PORT"] ?? "5432", CultureInfo.InvariantCulture),
            Database = configuration["POSTGRES_DB"] ?? "musx",
            Username = configuration["POSTGRES_USER"] ?? "musx",
            Password = configuration["POSTGRES_PASSWORD"]
        }.ConnectionString;
    }
}
