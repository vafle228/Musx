using Microsoft.EntityFrameworkCore;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Persistence.Catalog;
using Musx.Infrastructure.Persistence.Recognition;
using Musx.Infrastructure.Recognition;

namespace Musx.Worker.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddRecognition(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<RecognitionSettings>()
            .Bind(configuration.GetSection(RecognitionSettings.Section))
            .Validate(s => s.Valid(), "Проверьте настройки анализа и ключ внутреннего соединения.")
            .ValidateOnStart();
        return services.AddDbContext<AppDbContext>(options =>
                options.UseNpgsql(PostgresConnection.FromConfiguration(configuration)))
            .AddSingleton(TimeProvider.System)
            .AddSingleton<FragmentInbox>()
            .AddSingleton<WorkerState>()
            .AddSingleton<AudioAnalyzer>()
            .AddScoped<CatalogStore>()
            .AddScoped<DecisionImporter>()
            .AddScoped<AnalysisQueue>()
            .AddScoped<FingerprintStore>()
            .AddScoped<PredictionWriter>()
            .AddScoped<RecognitionControl>()
            .AddScoped<RecordingDecisions>()
            .AddScoped<AnalysisProcessor>()
            .AddHostedService<Heartbeat>()
            .AddHostedService<AnalysisWorker>();
    }
}
