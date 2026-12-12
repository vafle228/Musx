using System.Threading.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Musx.Api.Exceptions;
using Musx.Api.Filters;
using Musx.Api.Mappers;
using Musx.Api.OpenApi;
using Musx.Api.Services;
using Musx.Api.Settings;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Providers.YouTube;
using Musx.Infrastructure.Providers.YouTube.Interfaces;

namespace Musx.Api.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddApi(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddControllers()
            .ConfigureApiBehaviorOptions(options =>
                options.InvalidModelStateResponseFactory = _ => throw new ApiException(ApiErrors.InvalidRequest));

        services.AddOpenApi(options =>
        {
            options.AddDocumentTransformer<MusxDocumentTransformer>();
            options.AddOperationTransformer<PlaybackOperationTransformer>();
        });

        return services
            .AddSingleton<ExceptionMapper>()
            .AddDbContext<AppDbContext>(options => options.UseNpgsql(PostgresConnection.FromConfiguration(configuration)))
            .AddDesktopCors()
            .AddPlayback(configuration)
            .AddSearch()
            .AddYouTube(configuration);
    }

    private static IServiceCollection AddDesktopCors(this IServiceCollection services) =>
        services.AddCors(options => options.AddDefaultPolicy(policy => policy
            .WithOrigins("tauri://localhost", "http://tauri.localhost", "https://tauri.localhost")
            .WithMethods("GET", "HEAD", "POST", "PUT", "DELETE")
            .WithHeaders("Authorization", "Content-Type", "Range")));

    private static IServiceCollection AddPlayback(this IServiceCollection services, IConfiguration configuration) =>
        services
            .Configure<PlaybackSettings>(configuration.GetSection(PlaybackSettings.SectionName))
            .AddMemoryCache()
            .AddSingleton(TimeProvider.System)
            .AddSingleton<PlaybackStore>()
            .AddSingleton(_ => new ConcurrencyLimiter(new ConcurrencyLimiterOptions
            {
                PermitLimit = 4,
                QueueLimit = 0
            }))
            .AddScoped<PlayerSession>()
            .AddScoped<PreparationService>();

    private static IServiceCollection AddSearch(this IServiceCollection services) =>
        services
            .AddKeyedSingleton(SearchService.LimiterKey, (_, _) => new ConcurrencyLimiter(new ConcurrencyLimiterOptions
            {
                PermitLimit = 2,
                QueueLimit = 0
            }))
            .AddScoped<SearchService>();

    private static IServiceCollection AddYouTube(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<YouTubeSettings>()
            .Bind(configuration.GetSection(YouTubeSettings.SectionName))
            .Validate(settings => !string.IsNullOrWhiteSpace(settings.Executable))
            .ValidateOnStart();

        services.AddSingleton<IYouTubeResolver>(CreateResolver);
        services.AddSingleton<IYouTubeSearch>(provider =>
            new YouTubeSearch(provider.GetRequiredService<IOptions<YouTubeSettings>>().Value.Executable));

        services.AddHttpClient<YouTubeAudioClient>(YouTubeAudioClient.ClientName, client =>
                client.Timeout = TimeSpan.FromSeconds(30))
            .RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                ConnectTimeout = TimeSpan.FromSeconds(10)
            });

        return services;
    }

    private static YouTubeResolver CreateResolver(IServiceProvider provider)
    {
        var settings = provider.GetRequiredService<IOptions<YouTubeSettings>>().Value;
        var clock = provider.GetRequiredService<TimeProvider>();

        return new YouTubeResolver(settings.Executable, clock);
    }
}
