using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Musx.Core.Catalog;
using Musx.Infrastructure.Providers.Yandex;
using Musx.Infrastructure.Providers.YouTube;

namespace Musx.Infrastructure.Persistence.Catalog;

public sealed class DecisionImporter
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private readonly AppDbContext database;
    private readonly CatalogStore store;

    public DecisionImporter(AppDbContext database, CatalogStore store)
    {
        this.database = database;
        this.store = store;
    }

    public async Task<int> ImportAsync(Stream file, CancellationToken cancellationToken)
    {
        var lines = await JsonSerializer.DeserializeAsync<PairDecision[]>(file, Options, cancellationToken);
        if (lines is not { Length: > 0 })
            throw new InvalidDataException("Нужен непустой массив решений.");

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await store.LockAsync(cancellationToken);
        var saved = await database.Database.SqlQueryRaw<PairDecision>("""
            SELECT first_id AS "Left", second_id AS "Right", decision AS "Decision", decided_at AS "Date",
                reason AS "Reason", source AS "Source", false AS "Correct" FROM catalog.latest
            """).ToArrayAsync(cancellationToken);
        var changes = Validate(lines, saved);
        foreach (var pair in changes)
        {
            await database.Database.ExecuteSqlAsync($"""
                INSERT INTO catalog.decisions (first_id, second_id, decision, decided_at, reason, source)
                VALUES ({pair.Left}, {pair.Right}, {pair.Decision}, {pair.Date}, {pair.Reason}, {pair.Source})
                """, cancellationToken);
        }

        if (changes.Count > 0)
        {
            var ids = changes.SelectMany(pair => new[] { pair.Left, pair.Right }).Distinct().ToArray();
            await database.Database.ExecuteSqlAsync($"""
                UPDATE catalog.publications p SET review_at = NULL
                WHERE p.track_id = ANY({ids}) AND p.review_at IS NOT NULL
                AND NOT EXISTS (SELECT 1 FROM catalog.latest d
                    WHERE (d.first_id = p.track_id OR d.second_id = p.track_id)
                    AND d.decided_at <= p.review_at)
                """, cancellationToken);
            await store.RefreshGroupsAsync(ids, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return changes.Count;
    }

    private static List<PairDecision> Validate(PairDecision[] lines, PairDecision[] saved)
    {
        var all = saved.ToDictionary(pair => (pair.Left, pair.Right));
        var rows = new Dictionary<(string, string), int>();
        var changes = new List<PairDecision>();
        foreach (var (index, line) in lines.Index())
        {
            var row = index + 1;
            if (line == null || !ValidId(line.Left) || !ValidId(line.Right) || line.Left == line.Right
                || line.Decision is not ("same" or "different" or "possible" or "review")
                || line.Date == default || string.IsNullOrWhiteSpace(line.Reason) || string.IsNullOrWhiteSpace(line.Source))
                throw new InvalidDataException($"Строка {row}. Проверьте пару, решение, дату, источник и основание.");

            // PostgreSQL хранит время с точностью до микросекунды.
            var utc = line.Date.ToUniversalTime();
            var pair = line with { Date = utc.AddTicks(-(utc.Ticks % 10)) };
            if (string.CompareOrdinal(pair.Left, pair.Right) > 0)
                pair = pair with { Left = pair.Right, Right = pair.Left };

            var key = (pair.Left, pair.Right);
            if (!rows.TryAdd(key, row))
                throw new InvalidDataException($"Строки {rows[key]} и {row} задают одну пару дважды.");

            if (all.TryGetValue(key, out var prior))
            {
                if (pair.Date < prior.Date || (pair with { Correct = false }) == prior)
                    continue;
                if (pair.Date == prior.Date || !pair.Correct)
                    throw new InvalidDataException(
                        $"Строка {row}. Для пары {key} уже есть решение {prior.Decision}. " +
                        "Укажите более позднюю дату и correct=true для явного исправления.");
            }

            all[key] = pair;
            changes.Add(pair);
        }

        // Проверяем также отложенные пары. Иначе противоречие проявится только при появлении карточек.
        var groups = CatalogSnapshot.Create(all.Values.Where(pair => pair.Decision == "same")
            .Select(pair => (pair.Left, pair.Right, true)));
        foreach (var pair in all.Values.Where(pair => pair.Decision != "same"))
        {
            if (groups.Same(pair.Left, pair.Right) != true)
                continue;

            var conflicts = rows.Where(entry => groups.Same(pair.Left, entry.Key.Item1) == true
                && groups.Same(pair.Left, entry.Key.Item2) == true).Select(entry => entry.Value);
            throw new InvalidDataException($"Строки {string.Join(", ", conflicts)}. Объединение противоречит " +
                $"решению {pair.Decision} для {pair.Left} и {pair.Right}.");
        }

        return changes;
    }

    private static bool ValidId(string? id) => YouTubeResolver.IsValidId(id)
        || id != null && id.StartsWith("ym:", StringComparison.Ordinal) && YandexMusicProvider.IsValidId(id[3..]);
}
