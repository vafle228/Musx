using Musx.Api.Filters;
using Musx.Api.Services;
using Musx.Infrastructure.Persistence.Recognition;

namespace Musx.Api.Extensions;

public static class AdministrationExtensions
{
    public static IServiceCollection AddRecordingAdministration(this IServiceCollection services) =>
        services.AddScoped<AdministratorStore>()
            .AddScoped<AdministratorSession>()
            .AddScoped<ReviewPlayback>();

    public static async Task ChangeAdministratorAsync(this IServiceProvider services, string[] args)
    {
        if (args.Length != 3 || args[1] is not ("grant" or "revoke") || !Guid.TryParse(args[2], out var userId))
        {
            Console.Error.WriteLine("Укажите --recording-admin grant|revoke <ID аккаунта>.");
            Environment.ExitCode = 1;
            return;
        }

        await using var scope = services.CreateAsyncScope();
        var administrators = scope.ServiceProvider.GetRequiredService<AdministratorStore>();
        if (!await administrators.AccountExistsAsync(userId, CancellationToken.None))
        {
            Console.Error.WriteLine("Аккаунт не найден.");
            Environment.ExitCode = 1;
            return;
        }

        if (args[1] == "grant")
            await administrators.GrantAsync(userId, CancellationToken.None);
        else
            await administrators.RevokeAsync(userId, CancellationToken.None);

        Console.WriteLine(args[1] == "grant" ? "Роль администратора выдана." : "Роль администратора отозвана.");
    }
}
