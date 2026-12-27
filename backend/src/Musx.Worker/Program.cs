using Musx.Worker.Extensions;

namespace Musx.Worker;

public static class Program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
        builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning);
        builder.Services.AddControllers();
        builder.Services.AddRecognition(builder.Configuration);

        await using var app = builder.Build();
        app.MapControllers();
        await app.RunAsync();
    }
}
