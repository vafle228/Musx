using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Persistence.Recognition;

namespace Musx.Worker;

public sealed class Heartbeat : BackgroundService
{
    private readonly IServiceScopeFactory scopes;
    private readonly WorkerState state;
    private readonly FragmentInbox inbox;
    private readonly ILogger<Heartbeat> logger;
    private long previousTotal;
    private long previousIdle;

    public Heartbeat(IServiceScopeFactory scopes, WorkerState state, FragmentInbox inbox, ILogger<Heartbeat> logger)
    {
        this.scopes = scopes;
        this.state = state;
        this.inbox = inbox;
        this.logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        do
        {
            inbox.Purge([]);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var revisions = inbox.Revisions();
                if (revisions.Length != 0)
                {
                    var closed = await db.Database.SqlQuery<Guid>($"""
                        SELECT unnest({revisions}) EXCEPT SELECT revision FROM recognition.contents
                        WHERE revision=ANY({revisions})
                        """).ToArrayAsync(stoppingToken);
                    inbox.Purge(closed);
                }

                var queue = scope.ServiceProvider.GetRequiredService<AnalysisQueue>();
                var speed = state.Sample(await ReadLoadAsync(stoppingToken));
                await queue.HeartbeatAsync(state.Paused, speed, inbox.TakeLosses(), stoppingToken);
                state.Pulse();
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Нет связи с очередью анализа ({Type})", exception.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task<double> ReadLoadAsync(CancellationToken token)
    {
        if (!OperatingSystem.IsLinux())
            return 0;

        using var file = File.OpenText("/proc/stat");
        var row = await file.ReadLineAsync(token);
        var cpu = row!.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Take(8)
            .Select(value => long.Parse(value, CultureInfo.InvariantCulture)).ToArray();
        var total = cpu.Sum();
        var idle = cpu[3] + cpu[4];
        var load = previousTotal == 0 || total <= previousTotal ? 0 : 1 - (double)(idle - previousIdle) / (total - previousTotal);
        previousIdle = idle;
        previousTotal = total;

        return load;
    }
}
