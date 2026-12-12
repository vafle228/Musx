using Microsoft.EntityFrameworkCore;
using Musx.Api.Exceptions;
using Musx.Api.Models.Responses;
using Musx.Core.Entities;
using Musx.Infrastructure.Persistence;

namespace Musx.Api.Services;

public sealed class SessionService
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);

    private readonly AppDbContext database;
    private readonly TimeProvider clock;

    public SessionService(AppDbContext database, TimeProvider clock)
    {
        this.database = database;
        this.clock = clock;
    }

    public async Task<Session> CreateAsync(Account account, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var token = AccountToken.Create();
        var session = new DeviceSession
        {
            Account = account,
            TokenHash = AccountToken.Hash(token, ApiErrors.Unauthorized),
            ExpiresAt = now + Lifetime
        };

        if (database.Entry(account).State != EntityState.Added)
            await database.DeviceSessions.Where(item => item.UserId == account.UserId && item.ExpiresAt <= now)
                .ExecuteDeleteAsync(cancellationToken);

        database.DeviceSessions.Add(session);
        await database.SaveChangesAsync(cancellationToken);

        return new Session(token, session.ExpiresAt, Profile.From(account));
    }

    public async Task<Guid> AuthenticateAsync(string tokenHash, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var userId = await database.DeviceSessions
            .Where(item => item.TokenHash == tokenHash && item.ExpiresAt > now)
            .Select(item => (Guid?)item.UserId)
            .SingleOrDefaultAsync(cancellationToken);

        return userId ?? throw new ApiException(ApiErrors.Unauthorized);
    }

    public Task RevokeAsync(string tokenHash, CancellationToken cancellationToken) =>
        database.DeviceSessions.Where(item => item.TokenHash == tokenHash).ExecuteDeleteAsync(cancellationToken);
}
