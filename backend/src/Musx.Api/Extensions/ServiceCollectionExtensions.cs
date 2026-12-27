using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Musx.Api.Exceptions;
using Musx.Api.Filters;
using Musx.Api.Mappers;
using Musx.Api.Models.Requests;
using Musx.Api.OpenApi;
using Musx.Api.Services;
using Musx.Api.Services.Interfaces;
using Musx.Api.Settings;
using Musx.Core.Entities;
using Musx.Infrastructure.Mail;
using Musx.Infrastructure.Mail.Interfaces;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Persistence.Catalog;
using Musx.Infrastructure.Providers;
using Musx.Infrastructure.Providers.Yandex;
using Musx.Infrastructure.Providers.Yandex.Interfaces;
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
            options.AddSchemaTransformer((schema, context, _) =>
            {
                // В PATCH допустимо опустить имя, но null удаляет только фото.
                if (context.JsonTypeInfo.Type == typeof(ProfileChange) && schema.Properties?["name"] is OpenApiSchema name)
                {
                    schema.MinProperties = 1;
                    name.Type = JsonSchemaType.String;
                    name.MinLength = 1;
                }

                return Task.CompletedTask;
            });
        });

        return services
            .AddSingleton<ExceptionMapper>()
            .AddDbContext<AppDbContext>(options => options.UseNpgsql(PostgresConnection.FromConfiguration(configuration)))
            .AddSingleton(TimeProvider.System)
            .AddSingleton(Random.Shared)
            .AddDesktopCors()
            .AddAccounts()
            .AddRecordingAdministration()
            .AddRecognition(configuration)
            .AddPasswordReset(configuration)
            .AddPlayback(configuration)
            .AddScoped<HistoryService>()
            .AddScoped<PlaySignals>()
            .AddScoped<CollectionService>()
            .AddSingleton(_ => CreateImportLimiter())
            .AddScoped<TasteImportService>()
            .AddScoped<ImportWriter>()
            .AddScoped<TasteCatalog>()
            .AddScoped<TasteService>()
            .AddScoped<TastePreviewService>()
            .AddSearch()
            .AddProviders(configuration);
    }

    private static IServiceCollection AddDesktopCors(this IServiceCollection services) =>
        services.AddCors(options => options.AddDefaultPolicy(policy => policy
            .WithOrigins("tauri://localhost", "http://tauri.localhost", "https://tauri.localhost")
            .WithExposedHeaders("Date")
            .WithMethods("GET", "HEAD", "POST", "PUT", "PATCH", "DELETE")
            .WithHeaders("Authorization", "Content-Type", "Range")));

    private static IServiceCollection AddAccounts(this IServiceCollection services) =>
        services
            .Configure<PasswordHasherOptions>(options => options.IterationCount = 220_000)
            .AddScoped<IPasswordHasher<Account>, PasswordHasher<Account>>()
            .AddSingleton(_ => CreateAccountLimiter())
            .AddScoped<AccountSession>()
            .AddScoped<AccountService>()
            .AddScoped<SessionService>();

    private static PartitionedRateLimiter<Guid> CreateImportLimiter() =>
        PartitionedRateLimiter.Create<Guid, Guid>(userId =>
            RateLimitPartition.GetConcurrencyLimiter(userId, _ => new ConcurrencyLimiterOptions
            {
                PermitLimit = 1,
                QueueLimit = 0
            }));

    private static PartitionedRateLimiter<string> CreateAccountConcurrencyLimiter() =>
        PartitionedRateLimiter.Create<string, string>(_ =>
            RateLimitPartition.GetConcurrencyLimiter("accounts", _ => new ConcurrencyLimiterOptions
            {
                PermitLimit = 4,
                QueueLimit = 0
            }));

    private static PartitionedRateLimiter<string> CreateAccountLimiter() =>
        PartitionedRateLimiter.CreateChained(
            CreateAccountConcurrencyLimiter(),
            PartitionedRateLimiter.Create<string, string>(email =>
                RateLimitPartition.GetFixedWindowLimiter(email, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 10,
                    Window = TimeSpan.FromMinutes(1)
                })));

    private static IServiceCollection AddPasswordReset(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<PasswordResetSettings>()
            .Bind(configuration.GetSection(PasswordResetSettings.SectionName))
            .Validate(settings => settings.IsValid(), "Проверьте SMTP и адрес клиента в PasswordReset.")
            .ValidateOnStart();

        return services
            .AddKeyedSingleton(PasswordResetQueue.LimiterKey, (_, _) => CreateResetLimiter())
            .AddKeyedSingleton(PasswordResetService.ConfirmationLimiterKey, (_, _) => CreateResetLimiter())
            .AddSingleton<IPasswordResetSender>(provider =>
                new SmtpPasswordResetSender(provider.GetRequiredService<IOptions<PasswordResetSettings>>().Value))
            .AddScoped<PasswordResetService>()
            .AddSingleton<PasswordResetQueue>()
            .AddHostedService(provider => provider.GetRequiredService<PasswordResetQueue>());
    }

    private static PartitionedRateLimiter<string> CreateResetLimiter() =>
        PartitionedRateLimiter.CreateChained(
            CreateAccountConcurrencyLimiter(),
            PartitionedRateLimiter.Create<string, string>(_ =>
                RateLimitPartition.GetFixedWindowLimiter("all", _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 60,
                    Window = TimeSpan.FromMinutes(1)
                })),
            PartitionedRateLimiter.Create<string, string>(emailOrTokenHash =>
                RateLimitPartition.GetFixedWindowLimiter(emailOrTokenHash, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 3,
                    Window = TimeSpan.FromMinutes(15)
                })));

    private static IServiceCollection AddPlayback(this IServiceCollection services, IConfiguration configuration) =>
        services
            .Configure<PlaybackSettings>(configuration.GetSection(PlaybackSettings.SectionName))
            .AddMemoryCache()
            .AddSingleton<PlaybackTickets>()
            .AddScoped<PlaybackStore>()
            .AddSingleton<PrefixCache>()
            .AddSingleton(_ => new ConcurrencyLimiter(new ConcurrencyLimiterOptions
            {
                PermitLimit = 4,
                QueueLimit = 0
            }))
            .AddKeyedSingleton(PreparationService.PreloadLimiterKey, (_, _) => new ConcurrencyLimiter(new ConcurrencyLimiterOptions
            {
                PermitLimit = 3,
                QueueLimit = 0
            }))
            .AddScoped<PlayerSession>()
            .AddSingleton<WaveCatalog>()
            .AddScoped<WaveService>()
            .AddScoped<WaveSettingsService>()
            .AddScoped<QueueService>()
            .AddScoped<PreparationService>();

    private static IServiceCollection AddSearch(this IServiceCollection services) =>
        services
            .AddScoped<CatalogStore>()
            .AddScoped<DecisionImporter>()
            .AddSingleton<MusicCatalog>()
            .AddSingleton<IMusicCatalog>(provider => provider.GetRequiredService<MusicCatalog>())
            .AddHostedService(provider => provider.GetRequiredService<MusicCatalog>())
            .AddKeyedSingleton(SearchService.LimiterKey, (_, _) => new ConcurrencyLimiter(new ConcurrencyLimiterOptions
            {
                PermitLimit = 2,
                QueueLimit = 0
            }))
            .AddScoped<SearchService>();

    private static IServiceCollection AddProviders(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<YouTubeSettings>()
            .Bind(configuration.GetSection(YouTubeSettings.SectionName))
            .Validate(settings => !string.IsNullOrWhiteSpace(settings.Executable))
            .ValidateOnStart();

        services.AddSingleton<IYouTubeResolver>(CreateResolver);
        services.AddSingleton<IYouTubeSearch>(provider =>
            new YouTubeSearch(provider.GetRequiredService<IOptions<YouTubeSettings>>().Value.Executable,
                provider.GetRequiredService<TimeProvider>(), provider.GetRequiredService<MusicCatalog>().CloseManyAsync));

        services.AddOptions<YandexSettings>().Bind(configuration.GetSection(YandexSettings.SectionName)).ValidateOnStart();
        services.AddSingleton<IYandexAuthorization>(provider =>
        {
            var factory = provider.GetRequiredService<IHttpClientFactory>();

            return new YandexAuthorization(() => factory.CreateClient(YandexAuthorization.ClientName),
                provider.GetRequiredService<TimeProvider>());
        });
        services.AddSingleton<YandexConnections>();
        services.AddHttpClient(YandexAuthorization.ClientName).ConfigureAudioTransport();
        services.AddHttpClient<AudioStreamClient>(AudioStreamClient.ClientName).ConfigureAudioTransport();

        return services;
    }

    private static void ConfigureAudioTransport(this IHttpClientBuilder builder) =>
        builder.ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(30))
            .RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                ConnectTimeout = TimeSpan.FromSeconds(10)
            });

    private static YouTubeResolver CreateResolver(IServiceProvider provider)
    {
        var settings = provider.GetRequiredService<IOptions<YouTubeSettings>>().Value;
        var clock = provider.GetRequiredService<TimeProvider>();

        return new YouTubeResolver(settings.Executable, clock, provider.GetRequiredService<MusicCatalog>().CloseAsync);
    }
}
