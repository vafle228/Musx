using Microsoft.AspNetCore.Mvc.Filters;
using Musx.Api.Exceptions;
using Musx.Api.Models.Responses;
using Musx.Api.Services;

namespace Musx.Api.Filters;

public sealed class AccountSession : IAsyncAuthorizationFilter
{
    private const string Prefix = "Bearer ";
    private readonly SessionService sessions;

    public AccountSession(SessionService sessions)
    {
        this.sessions = sessions;
    }

    public Profile Profile { get; private set; } = null!;
    public Guid Id => Profile.UserId;
    public string TokenHash { get; private set; } = null!;

    public Task OnAuthorizationAsync(AuthorizationFilterContext context) =>
        AuthenticateAsync(ReadToken(context.HttpContext), context.HttpContext.RequestAborted);

    internal async Task AuthenticateAsync(string token, CancellationToken cancellationToken)
    {
        TokenHash = SessionService.Hash(token);
        Profile = await sessions.AuthenticateAsync(TokenHash, cancellationToken);
    }

    internal static string ReadToken(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        var authorization = http.Request.Headers.Authorization.ToString();
        if (!authorization.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            throw new ApiException(ApiErrors.Unauthorized);

        return authorization[Prefix.Length..];
    }
}
