using System.Threading.Channels;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;
using Musx.Api.Exceptions;
using Musx.Infrastructure.Mail;

namespace Musx.Api.Services;

public sealed class PasswordResetQueue : BackgroundService
{
    public const string LimiterKey = "password-reset";
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);
    private static readonly TimeSpan DeliveryTimeout = TimeSpan.FromSeconds(20);

    private readonly Channel<(string Email, DateTimeOffset ExpiresAt)> queue =
        Channel.CreateBounded<(string, DateTimeOffset)>(60);
    private readonly IServiceScopeFactory scopes;
    private readonly PartitionedRateLimiter<string> limiter;
    private readonly TimeProvider clock;
    private readonly PasswordResetSettings settings;
    private readonly ILogger<PasswordResetQueue> logger;

    public PasswordResetQueue(
        IServiceScopeFactory scopes,
        [FromKeyedServices(LimiterKey)] PartitionedRateLimiter<string> limiter,
        TimeProvider clock,
        IOptions<PasswordResetSettings> settings,
        ILogger<PasswordResetQueue> logger)
    {
        this.scopes = scopes;
        this.limiter = limiter;
        this.clock = clock;
        this.settings = settings.Value;
        this.logger = logger;
    }

    public void Enqueue(string address)
    {
        var email = AccountService.NormalizeEmail(address);
        if (!settings.Enabled)
            throw new ApiException(ApiErrors.ResetUnavailable);

        using var lease = limiter.AttemptAcquire(email);
        if (!lease.IsAcquired)
            throw new ApiException(ApiErrors.RateLimited);

        // Ищем аккаунт уже после ответа, чтобы время запроса не выдавало наличие адреса.
        if (!queue.Writer.TryWrite((email, clock.GetUtcNow() + Lifetime)))
            throw new ApiException(ApiErrors.ResetUnavailable);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var request in queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                timeout.CancelAfter(DeliveryTimeout);
                await using var scope = scopes.CreateAsyncScope();
                var resets = scope.ServiceProvider.GetRequiredService<PasswordResetService>();
                await resets.SendAsync(request.Email, request.ExpiresAt, timeout.Token);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                // SMTP-ошибка может включать почту, текст письма или ссылку.
                logger.LogError("Не удалось отправить письмо для смены пароля ({Type})", exception.GetType().Name);
            }
        }
    }
}
