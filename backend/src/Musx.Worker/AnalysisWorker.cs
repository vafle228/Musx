using Musx.Infrastructure.Persistence.Recognition;

namespace Musx.Worker;

public sealed class AnalysisWorker : BackgroundService
{
    private readonly IServiceScopeFactory scopes;
    private readonly WorkerState state;
    private readonly FragmentInbox inbox;
    private readonly ILogger<AnalysisWorker> logger;
    private bool registered;

    public AnalysisWorker(IServiceScopeFactory scopes, WorkerState state, FragmentInbox inbox, ILogger<AnalysisWorker> logger)
    {
        this.scopes = scopes;
        this.state = state;
        this.inbox = inbox;
        this.logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (state.Healthy && !state.Paused && await RunOneAsync(stoppingToken))
                    continue;
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Очередь распознавания недоступна ({Type})", exception.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250), stoppingToken);
        }
    }

    private async Task<bool> RunOneAsync(CancellationToken stoppingToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<AnalysisQueue>();
        if (!registered)
        {
            await queue.RegisterVersionAsync(stoppingToken);
            registered = true;
        }

        var job = await queue.ClaimAsync(stoppingToken);
        if (job == null)
            return false;

        var fragment = inbox.Next(job.Revision);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            var processor = scope.ServiceProvider.GetRequiredService<AnalysisProcessor>();
            var more = await processor.RunAsync(job, fragment, timeout.Token);
            inbox.Drop(fragment);
            await queue.FinishAsync(job, more || inbox.Next(job.Revision) != null, stoppingToken);
            state.Completed();
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            using var release = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await queue.ReleaseAsync(job, release.Token);
            throw;
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            var damaged = exception is InvalidDataException;
            if (damaged || job.Attempts >= RecognitionSettings.RetryLimit)
                inbox.Drop(fragment);

            logger.LogWarning("Ошибка распознавания ({Type})", exception.GetType().Name);
            await queue.FailAsync(job, damaged, stoppingToken);
        }

        return true;
    }
}
