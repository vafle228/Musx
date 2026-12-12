using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Musx.Api.OpenApi;

internal sealed class MusxDocumentTransformer : IOpenApiDocumentTransformer
{
    public Task TransformAsync(
        OpenApiDocument document,
        OpenApiDocumentTransformerContext context,
        CancellationToken cancellationToken)
    {
        document.Info.Title = "MusX API";
        document.Info.Version = "v1";
        document.Servers?.Clear();

        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes[PlaybackOperationTransformer.SessionScheme] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            Description = "Токен аккаунта или случайный 32-значный шестнадцатеричный идентификатор гостевого плеера."
        };
        document.Components.SecuritySchemes[PlaybackOperationTransformer.AccountScheme] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            Description = "Токен аккаунта из ответа на регистрацию или вход. После выхода или истечения срока войдите снова."
        };

        return Task.CompletedTask;
    }
}
