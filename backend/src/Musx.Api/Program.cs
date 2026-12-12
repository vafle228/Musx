using Microsoft.EntityFrameworkCore;
using Musx.Api.Extensions;
using Musx.Api.Middlewares;
using Musx.Infrastructure.Persistence;

public class Program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        // В строке запроса /media передаётся временный билет.
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
        builder.Services.AddApi(builder.Configuration);

        await using var app = builder.Build();
        if (args.Contains("--migrate", StringComparer.Ordinal))
        {
            await MigrateAsync(app.Services);
            return;
        }

        app.UseCors();
        app.UseMiddleware<ErrorHandlingMiddleware>();
        app.MapControllers();
        app.MapOpenApi();

        await app.RunAsync();
    }

    private static async Task MigrateAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        await database.Database.MigrateAsync();
    }
}
