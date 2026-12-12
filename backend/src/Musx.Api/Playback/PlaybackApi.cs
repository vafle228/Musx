using Microsoft.AspNetCore.Mvc;
using Microsoft.OpenApi;
using Musx.Infrastructure.Providers.YouTube;

namespace Musx.Api.Playback;

internal static class PlaybackApi
{
    public static void AddPlayback(this WebApplicationBuilder builder)
    {
        builder.Services.AddMemoryCache();
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<PlaybackStore>();
        builder.Services.AddSingleton<IYouTubeResolver>(
            new YouTubeResolver(builder.Configuration["YouTube:Executable"] ?? "yt-dlp"));
        builder.Services.AddHttpClient<AudioRelay>("YouTubeAudio", client => client.Timeout = TimeSpan.FromSeconds(30))
            .RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                ConnectTimeout = TimeSpan.FromSeconds(10)
            });
        builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
            .WithOrigins("tauri://localhost", "http://tauri.localhost", "https://tauri.localhost")
            .WithMethods("GET", "HEAD", "POST", "PUT", "DELETE")
            .WithHeaders("Authorization", "Content-Type", "Range")));
    }

    public static void MapPlayback(this WebApplication app)
    {
        var session = app.MapGroup("").WithTags("Playback").AddEndpointFilter(async (context, next) =>
        {
            var request = context.HttpContext.Request;
            var auth = request.Headers.Authorization.ToString();
            if (!auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                || !Guid.TryParseExact(auth[7..], "N", out var key))
                return Error(401, "unauthorized", "Нужен идентификатор сеанса.");
            context.HttpContext.Items["owner"] = key;
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(context);
        }).ProducesProblem(401).AddOpenApiOperationTransformer((operation, context, _) =>
        {
            var document = context.Document!;
            document.Components ??= new();
            document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
            document.Components.SecuritySchemes["playerSession"] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http, Scheme = "bearer",
                Description = "Случайный 32-значный шестнадцатеричный идентификатор сеанса плеера до появления аккаунтов."
            };
            operation.Security = [new() { [new OpenApiSecuritySchemeReference("playerSession", document)] = [] }];
            return Task.CompletedTask;
        });
        session.MapGet("/queue", (HttpContext http, PlaybackStore store) => store.GetQueue(Owner(http)))
            .WithName("GetQueue").WithSummary("Прочитать подтверждённую запись и версию очереди сеанса");
        session.MapPost("/preparations", Prepare)
            .WithName("PrepareAudio").WithSummary("Подготовить звук по идентификатору видео YouTube")
            .Produces<Preparation>(201).ProducesProblem(400).ProducesProblem(422).ProducesProblem(503);
        session.MapDelete("/preparations/{preparationId}", (string preparationId, HttpContext http, PlaybackStore store) =>
                store.Change(Owner(http), preparationId, null))
            .WithName("CancelPreparation").WithSummary("Отменить подготовку и отозвать ссылку")
            .Produces(204).ProducesProblem(404).ProducesProblem(409).ProducesProblem(410);
        session.MapPut("/queue/current", (long revision, Activation body, HttpContext http, PlaybackStore store) =>
                revision < 0 || string.IsNullOrWhiteSpace(body.PreparationId)
                    ? Error(400, "invalid", "Проверьте версию очереди и идентификатор подготовки.")
                    : store.Change(Owner(http), body.PreparationId, revision))
            .WithName("ActivatePreparation").WithSummary("Подтвердить переход после буферизации")
            .Produces<PlaybackQueue>().ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(410);

        var media = app.MapGroup("/media").WithTags("Playback")
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Parameters!.OfType<OpenApiParameter>().Single(p => p.Name == "ticket").Required = true;
                return Task.CompletedTask;
            });
        media.MapGet("/{mediaId}", Serve)
            .WithName("GetMedia").WithSummary("Прочитать звук целиком или по диапазону байтов")
            .Produces<Stream>(200, "audio/mp4").Produces<Stream>(206, "audio/mp4")
            .ProducesProblem(401).ProducesProblem(416).ProducesProblem(503);
        media.MapMethods("/{mediaId}", ["HEAD"], Serve)
            .WithName("HeadMedia").WithSummary("Получить размер и тип аудио без тела ответа");
    }

    private static string Owner(HttpContext http) => $"queue:{http.Items["owner"]}";
    private static readonly SemaphoreSlim Slots = new(4);

    private static async Task<IResult> Prepare(PrepareRequest body, HttpContext http, PlaybackStore store,
        IYouTubeResolver resolver, AudioRelay relay, IConfiguration config, CancellationToken cancellationToken)
    {
        if (body.Target is not { Type: "track", TrackId: var id } || !YouTubeResolver.IsValidId(id))
            return Error(400, "invalid", "Нужен идентификатор записи YouTube.");
        if (body.SourceId is not null && body.SourceId != "yt_" + id)
            return Error(422, "invalid_source", "Источник не соответствует записи.");
        if (!await Slots.WaitAsync(0, cancellationToken))
            return Error(503, "busy", "Все обработчики заняты. Попробуйте чуть позже.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            var source = await resolver.ResolveAsync(id, timeout.Token);
            var audio = await relay.PrepareAsync(source, timeout.Token);
            var request = http.Request;
            var prefix = request.Headers["X-Forwarded-Prefix"] == "/api" ? "/api" : "";
            var baseUrl = config["Playback:PublicBaseUrl"] is { Length: > 0 } publicUrl
                ? publicUrl.TrimEnd('/') : $"{request.Scheme}://{request.Host}{request.PathBase}{prefix}";
            var ready = store.Create(Owner(http), baseUrl, id, body.SourceId is null ? "auto" : "manual", audio);
            return Results.Created($"{baseUrl}/preparations/{ready.PreparationId}", ready);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Error(503, "timeout", "YouTube не ответил вовремя.");
        }
        catch (YouTubeException exception)
        {
            return Error(503, "unavailable", exception.Message);
        }
        catch (HttpRequestException)
        {
            return Error(503, "media_unavailable", "Не удалось прочитать начало записи.");
        }
        finally
        {
            Slots.Release();
        }
    }

    private static Task<IResult> Serve(string mediaId, string? ticket, [FromHeader(Name = "Range")] string? range,
        HttpContext http, PlaybackStore store, AudioRelay relay) =>
        store.Open(mediaId, ticket) is { } audio
            ? relay.StreamAsync(http, audio, range)
            : Task.FromResult(Error(401, "invalid_ticket", "Ссылка недействительна или истекла."));

    internal static IResult Error(int status, string code, string title) =>
        Results.Problem(statusCode: status, title: title, extensions: new Dictionary<string, object?> { ["code"] = code });
}
