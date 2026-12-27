using Musx.Api.Services;
using Musx.Infrastructure.Persistence.Catalog;
using Musx.Infrastructure.Persistence.Recognition;

namespace Musx.Api.Extensions;

public static class RecognitionExtensions
{
    public static IServiceCollection AddRecognition(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<RecognitionSettings>().Bind(configuration.GetSection(RecognitionSettings.Section))
            .Validate(s => s.Valid() && (!(s.Youtube || s.Yandex) ||
                s.Endpoint is { IsAbsoluteUri: true, Scheme: "http" or "https" }),
                "Проверьте настройки Recognition и отдельный ключ внутреннего соединения.")
            .ValidateOnStart();
        services.AddHttpClient(FragmentRelay.ClientName).RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(1)
            });

        return services.AddScoped<AnalysisQueue>()
            .AddScoped<RecordingDecisions>()
            .AddScoped<FingerprintStore>()
            .AddScoped<RecognitionControl>()
            .AddScoped<RecognitionReport>()
            .AddScoped<ReviewStore>()
            .AddScoped<RecordingAdministration>()
            .AddSingleton<FragmentRelay>()
            .AddHostedService(provider => provider.GetRequiredService<FragmentRelay>());
    }
}
