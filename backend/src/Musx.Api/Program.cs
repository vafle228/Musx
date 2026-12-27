using Microsoft.EntityFrameworkCore;
using Musx.Api.Extensions;
using Musx.Api.Middlewares;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Persistence.Catalog;

public class Program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        // В строке запроса /media передаётся временный билет.
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
        builder.Services.AddApi(builder.Configuration);

        await using var app = builder.Build();
        if (args.FirstOrDefault() == "--recording-admin")
        {
            await app.Services.ChangeAdministratorAsync(args);
            return;
        }

        if (args.FirstOrDefault() == "--catalog-pairs")
        {
            await ImportPairsAsync(app.Services, args);
            return;
        }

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

    private static async Task ImportPairsAsync(IServiceProvider services, string[] args)
    {
        try
        {
            if (args.Length != 2)
                throw new InvalidDataException("Укажите путь к JSON после --catalog-pairs.");

            await using var scope = services.CreateAsyncScope();
            await using var file = File.OpenRead(args[1]);
            var importer = scope.ServiceProvider.GetRequiredService<DecisionImporter>();
            var count = await importer.ImportAsync(file, CancellationToken.None);

            Console.WriteLine($"Сохранено решений — {count}.");
        }
        catch (Exception exception) when (exception is InvalidDataException or System.Text.Json.JsonException or IOException)
        {
            Console.Error.WriteLine(exception.Message);
            Environment.ExitCode = 1;
        }
    }

    private static async Task MigrateAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        await database.Database.MigrateAsync();
    }
}
