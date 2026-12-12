using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Musx.Api.Exceptions;
using Musx.Api.Models.Responses;
using Musx.Core.Entities;
using Musx.Infrastructure.Persistence;

namespace Musx.Api.Services;

public sealed class SessionService
{
    private const int TokenBytes = 32;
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
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(TokenBytes));
        var session = new DeviceSession { Account = account, TokenHash = Hash(token), ExpiresAt = now + Lifetime };

        if (database.Entry(account).State != EntityState.Added)
            await database.DeviceSessions.Where(item => item.UserId == account.UserId && item.ExpiresAt <= now)
                .ExecuteDeleteAsync(cancellationToken);

        database.DeviceSessions.Add(session);
        await database.SaveChangesAsync(cancellationToken);

        return new Session(token, session.ExpiresAt, new Profile(account.UserId, account.User.Username, account.Email));
    }

    public async Task<Profile> AuthenticateAsync(string tokenHash, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var profile = await database.DeviceSessions
            .Where(item => item.TokenHash == tokenHash && item.ExpiresAt > now)
            .Select(item => new Profile(item.UserId, item.Account.User.Username, item.Account.Email))
            .SingleOrDefaultAsync(cancellationToken);

        return profile ?? throw new ApiException(ApiErrors.Unauthorized);
    }

    public Task RevokeAsync(string tokenHash, CancellationToken cancellationToken) =>
        database.DeviceSessions.Where(item => item.TokenHash == tokenHash).ExecuteDeleteAsync(cancellationToken);

    public static string Hash(string token)
    {
        if (token.Length != TokenBytes * 2 || !token.All(char.IsAsciiHexDigit))
            throw new ApiException(ApiErrors.Unauthorized);

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(token)));
    }
}
