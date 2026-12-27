using Microsoft.EntityFrameworkCore;
using Musx.Infrastructure.Persistence.Catalog;

namespace Musx.Infrastructure.Persistence.Recognition;

public sealed class ReviewStore
{
    private readonly AppDbContext database;
    private readonly CatalogStore catalog;

    public ReviewStore(AppDbContext database, CatalogStore catalog)
    {
        this.database = database;
        this.catalog = catalog;
    }

    public async Task<bool> LockAsync(Guid user, Guid grant, CancellationToken token)
    {
        // Тот же порядок блокировок, что и при публикации прогноза. Показ подсказки и ответ не обгоняют друг друга.
        await catalog.LockAsync(token);
        return await database.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM recognition.administrators
                WHERE user_id={user} AND grant_id={grant} FOR SHARE) AS "Value"
            """).SingleAsync(token);
    }

    public Task<ReviewCounts> CountsAsync(Guid user, CancellationToken token) =>
        database.Database.SqlQuery<ReviewCounts>($"""
            SELECT count(*)::int AS "Total",count(*) FILTER(WHERE l.answer<>'unknown')::int AS "Completed",
                count(*) FILTER(WHERE l.answer='unknown')::int AS "Skipped"
            FROM recognition.review_queue p LEFT JOIN recognition.labels l ON l.prediction=p.id AND l.reviewer={user}
            WHERE p.blind
            """).SingleAsync(token);

    public async Task<Prediction?> NextAsync(Guid user, bool review, bool skipped, CancellationToken token)
    {
        var id = await database.Database.SqlQuery<Guid?>($"""
            SELECT p.id AS "Value" FROM recognition.review_queue p
            LEFT JOIN recognition.labels l ON l.prediction=p.id AND l.reviewer={user}
            LEFT JOIN recognition.exposures e ON e.first_id=p.first_id AND e.second_id=p.second_id AND e.reviewer={user}
            WHERE CASE WHEN {review} THEN p.current
                ELSE p.blind AND CASE WHEN {skipped} THEN l.answer='unknown' ELSE l.answer IS NULL END END
            ORDER BY CASE WHEN {review} THEN e.seen_at END NULLS FIRST,
                CASE WHEN {review} AND p.outcome='conflict' THEN 0 ELSE 1 END,
                CASE WHEN {skipped} THEN l.saved_at END,
                CASE WHEN NOT {review} THEN p.pinned END DESC,p.id
            LIMIT 1
            """).SingleOrDefaultAsync(token);
        if (!id.HasValue)
            return null;

        var pair = await FindAsync(id.Value, token, allowPinned: !review);
        if (review && pair != null)
            await ExposeAsync(pair, user, token);

        return pair;
    }

    public Task<Prediction?> FindAsync(Guid id, CancellationToken token, bool allowPinned = false) =>
        database.Database.SqlQuery<Prediction>($"""
            SELECT id AS "Id",first_id AS "First",first_revision AS "A",second_id AS "Second",
                second_revision AS "B",algorithm AS "Algorithm",scenario AS "Scenario",outcome AS "Outcome",
                confidence AS "Confidence",reason AS "Reason" FROM recognition.review_queue
            WHERE id={id} AND (current OR {allowPinned} AND pinned)
            """).SingleOrDefaultAsync(token);

    public Task ExposeHistoryAsync(Guid[] ids, Guid user, CancellationToken token) =>
        database.Database.ExecuteSqlAsync($"""
            INSERT INTO recognition.exposures(first_id,second_id,reviewer)
            SELECT DISTINCT first_id,second_id,{user} FROM catalog.recognition_decisions WHERE id=ANY({ids})
            ON CONFLICT DO NOTHING
            """, token);

    public Task ExposeAsync(Prediction pair, Guid user, CancellationToken token) =>
        database.Database.ExecuteSqlAsync($"""
            INSERT INTO recognition.exposures(first_id,second_id,reviewer) VALUES({pair.First},{pair.Second},{user})
            ON CONFLICT(first_id,second_id,reviewer) DO UPDATE SET seen_at=clock_timestamp()
            """, token);

    public async Task<bool> LabelAsync(Prediction pair, Guid user, string answer, string? treatment, string? comment,
        CancellationToken token) =>
        await database.Database.ExecuteSqlAsync($"""
            INSERT INTO recognition.labels AS l(prediction,reviewer,answer,treatment,comment,independent)
            SELECT {pair.Id},{user},{answer},{treatment},{comment},NOT EXISTS(
                SELECT FROM recognition.exposures WHERE first_id={pair.First} AND second_id={pair.Second} AND reviewer={user})
            ON CONFLICT(prediction,reviewer) DO UPDATE SET
                answer=excluded.answer,treatment=excluded.treatment,comment=excluded.comment,
                independent=excluded.independent,saved_at=clock_timestamp()
            WHERE l.answer='unknown'
            """, token) == 1;
}
