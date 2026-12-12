using Microsoft.AspNetCore.Mvc.Filters;
using Musx.Api.Models;

namespace Musx.Api.Filters;

public sealed class PlayerSession : IAsyncAuthorizationFilter
{
    private readonly AccountSession account;

    public PlayerSession(AccountSession account)
    {
        this.account = account;
    }

    public PlaybackOwner Owner { get; private set; }

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var token = AccountSession.ReadToken(context.HttpContext);
        if (token.Length == 32 && Guid.TryParseExact(token, "N", out var guest))
        {
            Owner = new PlaybackOwner(guest, Guest: true);
            return;
        }

        await account.AuthenticateAsync(token, context.HttpContext.RequestAborted);
        Owner = new PlaybackOwner(account.Id);
    }
}
