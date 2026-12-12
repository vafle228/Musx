using Microsoft.EntityFrameworkCore;
using Musx.Api.Playback;
using Musx.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);
builder.AddPlayback();
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(PostgresConnection.FromConfiguration(builder.Configuration)));
builder.Services.AddOpenApi(options => options.AddDocumentTransformer((document, _, _) =>
{
    document.Info.Title = "MusX API";
    document.Info.Version = "v1";
    document.Servers?.Clear();
    return Task.CompletedTask;
}));

var app = builder.Build();
if (args.Contains("--migrate", StringComparer.Ordinal))
{
    await using var scope = app.Services.CreateAsyncScope();
    var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await database.Database.MigrateAsync();
    return;
}

app.UseCors();
app.MapPlayback();
app.MapGet("/health", () => new HealthResponse("ok"))
    .WithName("GetHealth")
    .WithSummary("Проверить, что API отвечает");
app.MapOpenApi();
await app.RunAsync();

public record HealthResponse(string Status);
public partial class Program { }
