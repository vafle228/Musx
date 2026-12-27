using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Musx.Api.IntegrationTests.Fakes;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Persistence.Catalog;
using Musx.Worker;
using Musx.Worker.Extensions;
using Npgsql;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests.Recording;

public sealed class AnalysisWorkerTests
{
    [Test]
    public async Task ExecuteAsync_LeavesJobReadyAndResumesWithoutRestart_WhenLoadDrops()
    {
        var connection = Environment.GetEnvironmentVariable("MUSX_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection))
            Assert.Ignore("Для проверки Worker нужна тестовая БД MUSX_TEST_POSTGRES.");

        // Worker забирает любое готовое задание. Для отдельной очереди тестовой роли нужен CREATEDB.
        var settings = new NpgsqlConnectionStringBuilder(connection)
        {
            Database = $"musx_worker_{Guid.NewGuid():N}",
            Pooling = false
        };
        using var configuration = new ConfigurationManager { ["ConnectionStrings:Musx"] = settings.ConnectionString };
        var clock = new WorkerProbeClock();
        await using var services = new ServiceCollection().AddLogging().AddRecognition(configuration)
            .AddSingleton<TimeProvider>(clock).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var creator = db.GetService<IRelationalDatabaseCreator>();
        try
        {
            await creator.CreateAsync();
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            Assert.Ignore("Для проверки паузы Worker нужна отдельная временная БД и право CREATEDB.");
        }

        try
        {
            await db.Database.MigrateAsync();
            var card = new Publication("pause123456", "Title", "Artist", "music", 12000, null, null, "audio", 0, false);
            var catalog = scope.ServiceProvider.GetRequiredService<CatalogStore>();
            await catalog.ObserveAsync([new Observation(card, DateTimeOffset.UtcNow, true)], default);

            await CheckPauseAsync(db, services, clock);
        }
        finally
        {
            await creator.DeleteAsync();
        }
    }

    private static async Task CheckPauseAsync(AppDbContext db, IServiceProvider services, WorkerProbeClock clock)
    {
        // Запускаем только обработчик. Нагрузку и пульс задаём сами, независимо от загрузки хоста.
        var worker = services.GetServices<IHostedService>().OfType<AnalysisWorker>().Single();
        var state = services.GetRequiredService<WorkerState>();
        state.Pulse();
        state.Sample(0.95);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;

        await worker.StartAsync(token);
        try
        {
            await clock.WaitForTwoChecksAsync(token);
            var paused = await StatusAsync(db, token);
            state.Sample(0.1);
            while (await StatusAsync(db, token) != "waiting")
                await Task.Delay(25, token);

            var processed = await db.Database.SqlQueryRaw<long>("""SELECT processed AS "Value" FROM recognition.worker""")
                .SingleAsync(token);

            paused.Should().Be("ready");
            processed.Should().Be(1);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    private static Task<string> StatusAsync(AppDbContext db, CancellationToken token) =>
        db.Database.SqlQueryRaw<string>("""SELECT state AS "Value" FROM recognition.jobs""").SingleAsync(token);
}
