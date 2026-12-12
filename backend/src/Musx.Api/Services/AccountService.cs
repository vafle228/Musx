using System.Net.Mail;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Musx.Api.Exceptions;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Core.Entities;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Persistence.Configurations;

namespace Musx.Api.Services;

public sealed class AccountService
{
    private readonly AppDbContext database;
    private readonly SessionService sessions;
    private readonly IPasswordHasher<Account> hasher;
    private readonly PartitionedRateLimiter<string> limiter;

    public AccountService(
        AppDbContext database,
        SessionService sessions,
        IPasswordHasher<Account> hasher,
        PartitionedRateLimiter<string> limiter)
    {
        this.database = database;
        this.sessions = sessions;
        this.hasher = hasher;
        this.limiter = limiter;
    }

    public async Task<Session> RegisterAsync(Registration request, CancellationToken cancellationToken)
    {
        if (request.Name.Any(char.IsControl))
            throw new ApiException(ApiErrors.InvalidRequest);

        var email = NormalizeEmail(request.Email);
        cancellationToken.ThrowIfCancellationRequested();
        using var lease = LimitAttempts(email);

        var account = new Account { Email = email, User = new User { Username = request.Name.Trim() } };
        account.PasswordHash = hasher.HashPassword(account, request.Password);
        database.Accounts.Add(account);

        try
        {
            // Пользователь, аккаунт и первый сеанс сохраняются одной транзакцией.
            return await sessions.CreateAsync(account, cancellationToken);
        }
        catch (DbUpdateException exception) when (PostgresErrors.IsUniqueViolation(exception, AccountConfiguration.EmailIndex))
        {
            throw new ApiException(ApiErrors.AccountExists, exception);
        }
    }

    public async Task<Session> LoginAsync(Credentials request, CancellationToken cancellationToken)
    {
        var email = NormalizeEmail(request.Email);
        using var lease = LimitAttempts(email);
        var account = await database.Accounts.Include(item => item.User)
            .SingleOrDefaultAsync(item => item.Email == email, cancellationToken);

        if (account is null)
        {
            // Не пропускаем дорогую операцию при неизвестном адресе.
            hasher.HashPassword(new Account(), request.Password);
            throw new ApiException(ApiErrors.InvalidCredentials);
        }

        var result = hasher.VerifyHashedPassword(account, account.PasswordHash, request.Password);
        if (result == PasswordVerificationResult.Failed)
            throw new ApiException(ApiErrors.InvalidCredentials);

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
            account.PasswordHash = hasher.HashPassword(account, request.Password);

        return await sessions.CreateAsync(account, cancellationToken);
    }

    private static string NormalizeEmail(string value)
    {
        var email = value.Trim().ToLowerInvariant();
        if (email.Any(char.IsControl) || !MailAddress.TryCreate(email, out var address) || address.Address != email)
            throw new ApiException(ApiErrors.InvalidRequest);

        return email;
    }

    private RateLimitLease LimitAttempts(string email)
    {
        var lease = limiter.AttemptAcquire(email);
        if (lease.IsAcquired)
            return lease;

        lease.TryGetMetadata(MetadataName.RetryAfter, out var delay);
        lease.Dispose();
        var seconds = Math.Max(1, (int)Math.Ceiling(delay.TotalSeconds));

        throw new ApiException(ApiErrors.RateLimited with { RetryAfterSeconds = seconds });
    }
}
