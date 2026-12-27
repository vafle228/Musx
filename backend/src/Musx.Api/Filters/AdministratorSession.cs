using Microsoft.AspNetCore.Mvc.Filters;
using Musx.Api.Exceptions;
using Musx.Infrastructure.Persistence.Recognition;

namespace Musx.Api.Filters;

public sealed class AdministratorSession : IAsyncAuthorizationFilter
{
    private readonly AccountSession session;
    private readonly AdministratorStore administrators;

    public AdministratorSession(AccountSession session, AdministratorStore administrators)
    {
        this.session = session;
        this.administrators = administrators;
    }

    public Guid GrantId { get; private set; }

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        GrantId = await administrators.GrantIdAsync(session.Id, context.HttpContext.RequestAborted)
            ?? throw new ApiException(ApiErrors.AdministratorRequired);
    }
}
