using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Musx.Core.Repositories;
using Musx.Infrastructure.Database;
using Musx.Infrastructure.Repositories;

namespace Musx.Infrastructure.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddMusxInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddDbContext<AppDbContext>(options =>
            options.UseNpgsql(BuildConnectionStringFromConfig(configuration)));

        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IAlbumRepository, AlbumRepository>();

        return services;
    }

    private static string BuildConnectionStringFromConfig(IConfiguration configuration)
    {
        var connectionString = new StringBuilder();
        
        connectionString.AppendJoin(';', [
            $"Host={configuration["POSTGRES_HOST"]}",
            $"Port={configuration["POSTGRES_PORT"]}",
            $"Database={configuration["POSTGRES_DB"]}",
            $"Username={configuration["POSTGRES_USER"]}",
            $"Password={configuration["POSTGRES_PASSWORD"]}",
        ]);
        
        return connectionString.ToString();
    }
}