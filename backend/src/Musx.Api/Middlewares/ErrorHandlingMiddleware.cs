using System.Globalization;
using Musx.Api.Mappers;

namespace Musx.Api.Middlewares;

internal sealed class ErrorHandlingMiddleware
{
    private readonly RequestDelegate next;
    private readonly ExceptionMapper mapper;
    private readonly ILogger<ErrorHandlingMiddleware> logger;

    public ErrorHandlingMiddleware(RequestDelegate next, ExceptionMapper mapper, ILogger<ErrorHandlingMiddleware> logger)
    {
        this.next = next;
        this.mapper = mapper;
        this.logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (Exception exception) when (context.RequestAborted.IsCancellationRequested
                                          && exception is OperationCanceledException or IOException)
        {
            // Плеер закрыл соединение, например при перемотке.
        }
        catch (Exception exception)
        {
            await HandleAsync(context, exception);
        }
    }

    private async Task HandleAsync(HttpContext context, Exception exception)
    {
        var error = mapper.Map(exception);
        var response = context.Response;

        // Текст исходной ошибки может содержать URL с билетом или подписью CDN.
        if (error.Status >= StatusCodes.Status500InternalServerError)
            logger.LogError("Ошибка {Code} ({ExceptionType}), запрос {TraceId}",
                error.Code, exception.GetType().Name, context.TraceIdentifier);

        if (response.HasStarted)
        {
            // После передачи первых байтов JSON повредил бы аудиопоток.
            context.Abort();
            return;
        }

        if (error.Status != StatusCodes.Status416RangeNotSatisfiable)
            response.Clear();

        response.Headers.CacheControl = "no-store";
        response.StatusCode = error.Status;
        if (error.RetryAfterSeconds is int seconds)
            response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);

        if (!HttpMethods.IsHead(context.Request.Method))
            await Results.Problem(error.ToProblemDetails()).ExecuteAsync(context);
    }
}
