using Microsoft.EntityFrameworkCore;
using Musx.Core.Catalog;
using Musx.Core.Recognition;
using Musx.Infrastructure.Persistence;
using Musx.RecordingPilot;
using Musx.RecordingPilot.Signals;
using Npgsql;

namespace Musx.RecordingBenchmark;

internal static class Program
{
    private const int Samples = 64;
    private const int BatchSize = 10_000;
    private const int TimeoutSeconds = 120;

    public static async Task Main()
    {
        var connection = Environment.GetEnvironmentVariable("MUSX_BENCH_POSTGRES");
        var settings = new NpgsqlConnectionStringBuilder(connection);
        if (settings.Host is not ("localhost" or "127.0.0.1") || settings.Database != "mx035_bench")
            throw new InvalidOperationException("В MUSX_BENCH_POSTGRES нужна отдельная локальная база mx035_bench.");

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(20));
        var token = timeout.Token;
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).Options;
        await using var context = new AppDbContext(options);
        await context.Database.MigrateAsync(token);
        await using var database = new NpgsqlConnection(connection);
        await database.OpenAsync(token);
        Console.WriteLine($"PostgreSQL {database.ServerVersion}, .NET {Environment.Version}");
        CheckGroups();

        await RunAsync(database, 25, [BatchSize], token);
        await RunAsync(database, 5, [BatchSize], token);
        await RunAsync(database, 4, [BatchSize, 100_000, 1_000_000], token);
    }

    private static void CheckGroups()
    {
        var recordings = Enumerable.Range(0, 20).ToDictionary(i => $"track{i}", i => i < 10 ? "a" : "b");
        var groups = Enumerable.Range(1, 19).Where(i => i != 10).Select(i => ($"track{i - 1}", $"track{i}", true)).ToArray();
        var before = GroupingErrors.Measure(CatalogSnapshot.Create(groups), recordings);
        var after = GroupingErrors.Measure(CatalogSnapshot.Create([.. groups, ("track9", "track10", true)]), recordings);
        Console.WriteLine($"10+10: {before} -> {after}");
        if (before != new GroupingErrors(0, 0) || after != new GroupingErrors(1, 100))
            throw new InvalidDataException("Ошибки внутри групп посчитаны неверно.");
    }

    private static async Task RunAsync(NpgsqlConnection database, int seconds, int[] sizes, CancellationToken token)
    {
        await using var transaction = await database.BeginTransactionAsync(token);
        await using var prepare = new NpgsqlCommand("""
            CREATE TEMP TABLE samples (seed integer PRIMARY KEY, keys integer[], data bytea) ON COMMIT DROP;
            CREATE TEMP TABLE measured (LIKE recognition.fingerprints INCLUDING ALL) ON COMMIT DROP;
            """, database);
        await prepare.ExecuteNonQueryAsync(token);
        for (var seed = 0; seed < Samples; seed++)
        {
            var signal = Synthetic.Render(seed, seed % 2 == 0 ? "original" : "spatial", seconds);
            var chromaprint = await AudioTools.FingerprintAsync(signal, token);
            var fingerprint = AudioFingerprint.Extract(0, signal.Left, signal.Right, chromaprint, token);
            var data = fingerprint.Encode();
            if (AudioFingerprint.Decode(data).EndMs != seconds * 1_000)
                throw new InvalidDataException("Искажена длительность отпечатка.");

            await using var sample = new NpgsqlCommand("INSERT INTO samples VALUES ($1,$2,$3)", database);
            sample.Parameters.AddWithValue(seed);
            sample.Parameters.AddWithValue(fingerprint.Keys);
            sample.Parameters.AddWithValue(data);
            await sample.ExecuteNonQueryAsync(token);
        }

        var count = 0;
        foreach (var size in sizes)
        {
            while (count < size)
            {
                await using var add = new NpgsqlCommand("""
                    INSERT INTO measured (revision,algorithm,start_ms,end_ms,keys,data)
                    SELECT gen_random_uuid(), 'stereo-1', 0, $1, s.keys, s.data
                    FROM generate_series($2,$3) i JOIN samples s ON i % $4 = s.seed
                    """, database) { CommandTimeout = TimeoutSeconds };
                add.Parameters.AddWithValue(seconds * 1000);
                add.Parameters.AddWithValue(count);
                add.Parameters.AddWithValue(count + BatchSize - 1);
                add.Parameters.AddWithValue(Samples);
                count += await add.ExecuteNonQueryAsync(token);
            }

            await MeasureAsync(database, seconds, size, token);
        }

        await transaction.CommitAsync(token);
    }

    private static async Task MeasureAsync(NpgsqlConnection database, int seconds, int size, CancellationToken token)
    {
        await using var measure = new NpgsqlCommand("""
            SELECT count(*), sum(octet_length(data)), pg_table_size('measured'),
                pg_indexes_size('measured'), pg_total_relation_size('measured')
            FROM measured
            """, database) { CommandTimeout = TimeoutSeconds };
        await using var reader = await measure.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token) || reader.GetInt64(0) != size)
            throw new InvalidDataException("Количество отпечатков не совпало с планом.");

        Console.WriteLine($"seconds={seconds} publications={size} raw={reader.GetInt64(1)} " +
            $"table={reader.GetInt64(2)} indexes={reader.GetInt64(3)} total={reader.GetInt64(4)}");
    }
}
