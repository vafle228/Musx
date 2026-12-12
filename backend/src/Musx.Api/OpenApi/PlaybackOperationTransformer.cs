using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using Musx.Api.Filters;

namespace Musx.Api.OpenApi;

internal sealed class PlaybackOperationTransformer : IOpenApiOperationTransformer
{
    public const string SessionScheme = "playerSession";

    public Task TransformAsync(
        OpenApiOperation operation,
        OpenApiOperationTransformerContext context,
        CancellationToken cancellationToken)
    {
        var metadata = context.Description.ActionDescriptor.EndpointMetadata;

        if (metadata.OfType<ServiceFilterAttribute>().Any(filter => filter.ServiceType == typeof(PlayerSession)))
        {
            var reference = new OpenApiSecuritySchemeReference(SessionScheme, context.Document!);
            operation.Security = [new OpenApiSecurityRequirement { [reference] = [] }];
        }

        // Пропущенный билет обрабатывает плеер с кодом 401, до автоматической валидации MVC его не доводим.
        var ticket = operation.Parameters?.OfType<OpenApiParameter>().SingleOrDefault(parameter => parameter.Name == "ticket");
        if (ticket is not null)
            ticket.Required = true;

        return Task.CompletedTask;
    }
}
