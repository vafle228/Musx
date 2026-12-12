using System.Net.Mail;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Musx.Api.Exceptions;
using Musx.Api.Models;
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
        var name = NormalizeName(request.Name);
        var email = NormalizeEmail(request.Email);
        cancellationToken.ThrowIfCancellationRequested();
        using var lease = LimitAttempts(email);

        var account = new Account { Email = email, User = new User { Username = name } };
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

        // Сброс либо опередит проверку пароля, либо отзовёт и этот сеанс.
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var account = await database.Accounts
            .FromSql($"""SELECT * FROM "Accounts" WHERE "Email" = {email} FOR UPDATE""")
            .Include(item => item.User)
            .SingleOrDefaultAsync(cancellationToken);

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

        var session = await sessions.CreateAsync(account, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return session;
    }

    public async Task<Profile> GetProfileAsync(Guid userId, CancellationToken cancellationToken)
    {
        var account = await database.Accounts.AsNoTracking()
            .Include(item => item.User)
            .SingleAsync(item => item.UserId == userId, cancellationToken);

        return Profile.From(account);
    }

    public async Task<Profile> UpdateProfileAsync(Guid userId, ProfileChange change, CancellationToken cancellationToken)
    {
        if (!change.HasName && !change.HasAvatar)
            throw new ApiException(ApiErrors.InvalidRequest);

        var name = change.HasName ? NormalizeName(change.Name) : null;
        var avatar = ReadAvatar(change.Avatar);

        await database.Users.Where(user => user.Id == userId).ExecuteUpdateAsync(setters =>
        {
            if (name is not null)
                setters.SetProperty(user => user.Username, name);

            if (change.HasAvatar)
                setters.SetProperty(user => user.Avatar, avatar);
        }, cancellationToken);

        return await GetProfileAsync(userId, cancellationToken);
    }

    public Task UpdateAppearanceAsync(Guid userId, Appearance appearance, CancellationToken cancellationToken) =>
        database.Accounts.Where(account => account.UserId == userId).ExecuteUpdateAsync(setters => setters
            .SetProperty(account => account.Theme, appearance.Theme)
            .SetProperty(account => account.Material, appearance.Material)
            .SetProperty(account => account.Accent, appearance.Accent), cancellationToken);

    private static Uri? ReadAvatar(string? value)
    {
        if (value is null)
            return null;

        const string prefix = "data:image/jpeg;base64,";
        if (!value.StartsWith(prefix, StringComparison.Ordinal) || value.Any(char.IsWhiteSpace))
            throw new ApiException(ApiErrors.InvalidRequest);

        var bytes = new byte[value.Length];
        if (!Convert.TryFromBase64Chars(value.AsSpan(prefix.Length), bytes, out var length)
            || bytes.AsSpan(0, length) is not [0xff, 0xd8, 0xff, .., 0xff, 0xd9])
            throw new ApiException(ApiErrors.InvalidRequest);

        return new Uri(value, UriKind.Absolute);
    }

    private static string NormalizeName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl))
            throw new ApiException(ApiErrors.InvalidRequest);

        return value.Trim();
    }

    internal static string NormalizeEmail(string value)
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
