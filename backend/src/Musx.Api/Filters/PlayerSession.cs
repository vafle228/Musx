using Microsoft.AspNetCore.Mvc.Filters;
using Musx.Api.Exceptions;

namespace Musx.Api.Filters;

// До появления аккаунтов клиент создаёт отдельный идентификатор для каждой вкладки.
public sealed class PlayerSession : IAuthorizationFilter
{
    private const string Prefix = "Bearer ";

    public Guid Id { get; private set; }

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var http = context.HttpContext;
        var authorization = http.Request.Headers.Authorization.ToString();

        if (!authorization.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
            || !Guid.TryParseExact(authorization.AsSpan(Prefix.Length), "N", out var id))
            throw new ApiException(ApiErrors.Unauthorized);

        Id = id;
        http.Response.Headers.CacheControl = "no-store";
    }
}
