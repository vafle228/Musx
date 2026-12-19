using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Musx.Api.Exceptions;
using Musx.Api.Models.Requests;
using Musx.Core.Entities;
using Musx.Infrastructure.Mail;
using Musx.Infrastructure.Mail.Interfaces;
using Musx.Infrastructure.Persistence;

namespace Musx.Api.Services;

public sealed class PasswordResetService
{
    internal const string ConfirmationLimiterKey = "password-reset-confirm";
    private static readonly TimeSpan RestoreTimeout = TimeSpan.FromSeconds(5);

    private readonly AppDbContext database;
    private readonly PlaybackStore playback;
    private readonly YandexConnections connections;
    private readonly IPasswordHasher<Account> hasher;
    private readonly PartitionedRateLimiter<string> limiter;
    private readonly TimeProvider clock;
    private readonly IPasswordResetSender sender;
    private readonly PasswordResetSettings settings;

    public PasswordResetService(
        AppDbContext database,
        PlaybackStore playback,
        YandexConnections connections,
        IPasswordHasher<Account> hasher,
        [FromKeyedServices(ConfirmationLimiterKey)] PartitionedRateLimiter<string> limiter,
        TimeProvider clock,
        IPasswordResetSender sender,
        IOptions<PasswordResetSettings> settings)
    {
        this.database = database;
        this.playback = playback;
        this.connections = connections;
        this.hasher = hasher;
        this.limiter = limiter;
        this.clock = clock;
        this.sender = sender;
        this.settings = settings.Value;
    }

    public async Task SendAsync(string email, DateTimeOffset expiresAt, CancellationToken cancellationToken)
    {
        if (expiresAt <= clock.GetUtcNow())
            return;

        var previous = await database.Accounts.Where(account => account.Email == email)
            .Select(account => new { account.UserId, account.ResetHash, account.ResetExpiresAt })
            .SingleOrDefaultAsync(cancellationToken);
        if (previous is null)
            return;

        var token = AccountToken.Create();
        var hash = AccountToken.Hash(token, ApiErrors.InvalidResetLink);
        // Ссылка могла быть использована после чтения. Сетевую отправку выполняем без блокировки строки.
        var updated = await database.Accounts
            .Where(account => account.UserId == previous.UserId && account.ResetHash == previous.ResetHash)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(account => account.ResetHash, hash)
                .SetProperty(account => account.ResetExpiresAt, expiresAt), cancellationToken);

        if (updated == 0)
            return;

        try
        {
            // Фрагмент остаётся в браузере и не попадает в журнал HTTP-запросов.
            var link = new UriBuilder(settings.PublicUrl) { Fragment = $"reset={token}" }.Uri;
            await sender.SendAsync(email, link, cancellationToken);
        }
        catch
        {
            // Даже при таймауте SMTP возвращаем прежний срок, если ссылку ещё не сменили и не использовали.
            using var cleanup = new CancellationTokenSource(RestoreTimeout);
            await database.Accounts
                .Where(account => account.UserId == previous.UserId && account.ResetHash == hash)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(account => account.ResetHash, previous.ResetHash)
                    .SetProperty(account => account.ResetExpiresAt, previous.ResetExpiresAt), cleanup.Token);
            throw;
        }
    }

    public async Task ConfirmAsync(ResetConfirmation request, CancellationToken cancellationToken)
    {
        var hash = AccountToken.Hash(request.Token, ApiErrors.InvalidResetLink);
        using var lease = limiter.AttemptAcquire(hash);
        if (!lease.IsAcquired)
            throw new ApiException(ApiErrors.RateLimited);

        // Параллельное подтверждение дождётся конца транзакции и уже не найдёт этот хеш.
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var account = await database.Accounts
            .FromSql($"""SELECT * FROM "Accounts" WHERE "ResetHash" = {hash} FOR UPDATE""")
            .SingleOrDefaultAsync(cancellationToken);
        if (account?.ResetExpiresAt is null || account.ResetExpiresAt <= clock.GetUtcNow())
            throw new ApiException(ApiErrors.InvalidResetLink);

        account.PasswordHash = hasher.HashPassword(account, request.NewPassword);
        account.ResetHash = null;
        account.ResetExpiresAt = null;
        await database.DeviceSessions.Where(session => session.UserId == account.UserId)
            .ExecuteDeleteAsync(cancellationToken);
        await playback.ClearYandexForResetAsync(account.UserId, cancellationToken);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        // После смены пароля отзыв аудиобилетов уже не должен зависеть от PostgreSQL или HTTP-запроса.
        connections.Disconnect(account.UserId, null);
    }
}
