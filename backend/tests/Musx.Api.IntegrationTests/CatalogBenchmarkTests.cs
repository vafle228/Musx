using System.Diagnostics;
using System.Net.Http.Json;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Musx.Api.IntegrationTests.Fixtures;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Api.Services;
using Musx.Api.Services.Interfaces;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Persistence.Catalog;
using Npgsql;
using NUnit.Framework;

namespace Musx.Api.IntegrationTests;

// Отдельный запуск по инструкции docs/catalog-benchmark.md. Провайдеры и CDN работают в памяти.
[TestFixture]
public sealed class CatalogBenchmarkTests : PlaybackFixture
{
    private const string TargetId = "mx340000001";
    private const int Repeats = 5;
    private static readonly string[] Queries = ["Glass Harbor", "First Harbor", "Elara Tide", "Amber Coast"];
    private readonly string? connection = Environment.GetEnvironmentVariable("MUSX_BENCH_POSTGRES");

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddDbContext<AppDbContext>(options => options.UseNpgsql(connection));
        services.AddSingleton<IMusicCatalog>(provider => provider.GetRequiredService<MusicCatalog>());
    }

    [Test, Explicit("Нужна отдельная пустая локальная БД mx034_bench после --migrate")]
    public async Task Search_ReportsLatency_WithConcurrentCatalogWrites()
    {
        var settings = new NpgsqlConnectionStringBuilder(connection);
        if (settings.Host is not ("127.0.0.1" or "localhost")
            || settings.Database is not ("mx034_bench" or "mx034_bench_2" or "mx034_bench_3"))
            Assert.Fail("Укажите отдельную локальную БД mx034_bench в MUSX_BENCH_POSTGRES.");

        await using var database = new NpgsqlConnection(connection);
        await database.OpenAsync();
        await using var check = new NpgsqlCommand("SELECT count(*) FROM catalog.recordings", database);
        (await check.ExecuteScalarAsync()).Should().Be(0L, "для замера нужна пустая БД");
        TestContext.Progress.WriteLine($"PostgreSQL {database.ServerVersion}, .NET {Environment.Version}");
        var previous = 0;
        foreach (var count in new[] { 10_000, 100_000, 1_000_000 })
        {
            await SeedAsync(database, previous, count);
            previous = count;
            await SearchPassAsync([]);
            await MeasureSearchAsync(count, false);
            await MeasureSearchAsync(count, true);
        }

        await MeasurePlaybackAsync(database);
    }

    private static async Task SeedAsync(NpgsqlConnection database, int previous, int count)
    {
        await using var seed = new NpgsqlCommand("""
            WITH inserted AS (
                INSERT INTO catalog.recordings(origin)
                SELECT 'mx34' || lpad(i::text, 7, '0') FROM generate_series(@start, @finish) AS i
                RETURNING id, origin
            )
            INSERT INTO catalog.publications
                (track_id, recording_id, title, previous, artist, duration_ms, kind, observed_at, public_at)
            SELECT origin, id,
                CASE WHEN origin = 'mx340000001' THEN 'Glass Harbor' ELSE 'Wave ' || origin END,
                CASE WHEN origin = 'mx340000001' THEN ARRAY['First Harbor']
                     WHEN right(origin, 2) = '00' THEN ARRAY['Old ' || origin] ELSE ARRAY[]::text[] END,
                CASE WHEN origin = 'mx340000001' THEN 'Elara Tide' ELSE 'Artist ' || right(origin, 4) END,
                180000, 'music', now(), now()
            FROM inserted;

            INSERT INTO catalog.artists(name, aliases)
            SELECT 'Elara Tide', ARRAY['Amber Coast'] WHERE @start = 1;
            INSERT INTO catalog.artists(name, aliases)
            SELECT 'Artist ' || lpad(i::text, 4, '0'), ARRAY['Alias ' || i] FROM generate_series(0, 9999) AS i
            WHERE @start = 1;
            INSERT INTO catalog.credits(artist_id, recording_id, role, position)
            SELECT a.id, p.recording_id, 'main', 1 FROM catalog.artists a
            JOIN catalog.publications p ON p.artist = a.name
            WHERE right(p.track_id, 7)::int BETWEEN @start AND @finish
              AND (p.track_id = 'mx340000001' OR right(p.track_id, 7)::int % 11 = 0);
            ANALYZE catalog.publications;
            ANALYZE catalog.recordings;
            ANALYZE catalog.artists;
            ANALYZE catalog.credits;
            """, database) { CommandTimeout = 300 };
        seed.Parameters.AddWithValue("start", previous + 1);
        seed.Parameters.AddWithValue("finish", count);

        await seed.ExecuteNonQueryAsync();
    }

    private async Task MeasureSearchAsync(int count, bool writing)
    {
        using var stop = new CancellationTokenSource();
        var writer = writing ? WriteBatchesAsync(stop.Token) : Task.FromResult(0);
        var samples = new List<double>();
        try
        {
            for (var i = 0; i < Repeats; i++)
                await SearchPassAsync(samples);
        }
        finally
        {
            await stop.CancelAsync();
            var batches = await writer;
            TestContext.Progress.WriteLine($"{count}, batches={batches}, search {Report(samples)}");
        }
    }

    private async Task<int> WriteBatchesAsync(CancellationToken stopping)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).Options;
        await using var database = new AppDbContext(options);
        var store = new CatalogStore(database);
        var cards = await store.PublicationsAsync(Enumerable.Range(2, 20).Select(i => $"mx34{i:D7}").ToArray(),
            CancellationToken.None);
        cards.Should().HaveCount(20);
        var batches = 0;
        do
        {
            var now = DateTimeOffset.UtcNow;
            await store.ObserveAsync(cards.Select(card => new Observation(card, now, true)), CancellationToken.None);
            batches++;
        } while (!stopping.IsCancellationRequested);

        return batches;
    }

    private async Task SearchPassAsync(List<double> samples)
    {
        foreach (var query in Queries)
        {
            var started = Stopwatch.GetTimestamp();
            using var response = await Client.PostAsJsonAsync("/search", new { query });
            response.EnsureSuccessStatusCode();
            var page = await response.Content.ReadFromJsonAsync<SearchPage>();
            samples.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            page!.Items.Should().ContainSingle().Which.TrackId.Should().Be(TargetId);
        }
    }

    private async Task MeasurePlaybackAsync(NpgsqlConnection database)
    {
        await StartAndSwitchAsync([], []);
        await PlaybackPassAsync(false);
        // Держим ту же блокировку, которую берёт CatalogStore при записи пачки.
        await using var transaction = await database.BeginTransactionAsync();
        await using var gate = new NpgsqlCommand("SELECT pg_advisory_xact_lock(34001, 1)", database, transaction);
        await gate.ExecuteNonQueryAsync();
        Search.Results = [new("writegate01", "Test", "Channel", TimeSpan.FromMinutes(3), "music")];
        using var trigger = await Client.PostAsJsonAsync("/search", new { query = "Test" });
        trigger.EnsureSuccessStatusCode();
        await using var blocked = new NpgsqlCommand("""
            SELECT EXISTS (SELECT FROM pg_locks WHERE locktype = 'advisory' AND NOT granted
                AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
                AND classid = 34001 AND objid = 1)
            """, database, transaction);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (await blocked.ExecuteScalarAsync(timeout.Token) is not true)
            await Task.Delay(10, timeout.Token);

        await PlaybackPassAsync(true).WaitAsync(TimeSpan.FromSeconds(10));
        await transaction.RollbackAsync();

        // После снятия блокировки ждём обработки последней отправленной карточки перед остановкой сервера.
        Search.Results = [new("flushgate01", "Marker", "Channel", TimeSpan.FromMinutes(3), "music")];
        using var marker = await Client.PostAsJsonAsync("/search", new { query = "Marker" });
        marker.EnsureSuccessStatusCode();
        await using var flushed = new NpgsqlCommand(
            "SELECT EXISTS (SELECT FROM catalog.publications WHERE track_id = 'flushgate01')", database);
        using var drain = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (await flushed.ExecuteScalarAsync(drain.Token) is not true)
            await Task.Delay(10, drain.Token);
    }

    private async Task PlaybackPassAsync(bool blocked)
    {
        var starts = new List<double>();
        var switches = new List<double>();
        for (var i = 0; i < Repeats; i++)
            await StartAndSwitchAsync(starts, switches);
        TestContext.Progress.WriteLine($"blocked={blocked}, start {Report(starts)}, switch {Report(switches)}");
    }

    private async Task StartAndSwitchAsync(List<double> starts, List<double> switches)
    {
        StartNewSession();
        var started = Stopwatch.GetTimestamp();
        await PrepareAndActivateAsync();
        starts.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);

        started = Stopwatch.GetTimestamp();
        const string nextId = "mx340000099";
        using var prepare = await Client.PostAsJsonAsync("/preparations", new PrepareRequest(new Target("track", nextId)));
        prepare.EnsureSuccessStatusCode();
        var next = (await prepare.Content.ReadFromJsonAsync<Preparation>())!;
        using var activation = await ActivateAsync(next, 1);
        activation.EnsureSuccessStatusCode();
        switches.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        next.Track.TrackId.Should().Be(nextId);
    }

    private static string Report(List<double> samples)
    {
        if (samples.Count == 0)
            return "нет данных";

        samples.Sort();
        var median = (samples[(samples.Count - 1) / 2] + samples[samples.Count / 2]) / 2;
        return $"n={samples.Count}, median={median:F2} ms, p95={samples[(int)Math.Ceiling(samples.Count * 0.95) - 1]:F2} ms";
    }
}
