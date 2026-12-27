using Microsoft.EntityFrameworkCore;

namespace Musx.Infrastructure.Persistence.Catalog;

// Команда, проверка прав, состояние алгоритма и изменение каталога входят в одну транзакцию вызывающего.
public sealed class RecordingDecisions
{
    private readonly AppDbContext database;
    private readonly CatalogStore store;
    private readonly DecisionImporter importer;

    public RecordingDecisions(AppDbContext database, CatalogStore store, DecisionImporter importer)
    {
        this.database = database;
        this.store = store;
        this.importer = importer;
    }

    public async Task<DecisionResult> ApplyAsync(RecordingDecision decision, CancellationToken cancellationToken)
    {
        var pair = decision.Ordered();
        if (pair.Left == pair.Right || string.IsNullOrWhiteSpace(pair.Reason)
            || pair.Kind is not ("same" or "different" or "review") && !pair.Relation)
            throw new ArgumentException("Недопустимое решение каталога.", nameof(decision));

        await LockAsync(cancellationToken);
        if (!await CurrentAsync(pair, cancellationToken))
            return new DecisionResult(null, "stale", 0);
        if (pair.Relation && !await SeparatedAsync(pair, cancellationToken))
            return new DecisionResult(null, "pending", 0);

        var automatic = pair.Algorithm != null;
        if (automatic && !pair.Relation)
        {
            var manual = await database.Database.SqlQuery<string>($"""
                SELECT decision AS "Value" FROM catalog.latest
                WHERE first_id={pair.Left} AND second_id={pair.Right}
                """).SingleOrDefaultAsync(cancellationToken);
            if (manual != null)
                return new DecisionResult(null, manual == pair.Kind ? "duplicate" : "conflict", 0);
        }

        var prior = await database.Database.SqlQuery<string>($"""
            SELECT CASE
                WHEN algorithm IS NULL AND {automatic} AND active AND decision <> {pair.Kind} THEN 'conflict'
                WHEN algorithm IS NULL AND {automatic} AND active THEN 'duplicate'
                WHEN status='rolled_back' AND {automatic} THEN 'conflict'
                WHEN status='suspended' AND algorithm={pair.Algorithm} THEN 'pending'
                WHEN algorithm IS NOT DISTINCT FROM {pair.Algorithm} AND decision={pair.Kind}
                    AND first_revision={pair.LeftRevision} AND second_revision={pair.RightRevision}
                    AND status IN ('applied', 'conflict') THEN 'duplicate'
                ELSE 'replace' END AS "Value"
            FROM catalog.recognition_decisions
            WHERE first_id={pair.Left} AND second_id={pair.Right}
                AND relation={pair.Relation} AND status <> 'superseded'
            """).SingleOrDefaultAsync(cancellationToken);
        if (prior is not (null or "replace"))
            return new DecisionResult(null, prior, 0);

        if (!automatic && !pair.Relation)
        {
            var saved = await CorrectAsync(pair, cancellationToken);
            if (!saved)
                return new DecisionResult(null, "conflict", 0);
        }
        else
        {
            if (prior != null)
                await SupersedeAsync(pair, cancellationToken);
            if (!pair.Relation && pair.Kind != "review")
                await store.ReleaseReviewAsync([pair.Left, pair.Right], cancellationToken);
        }

        var id = Guid.NewGuid();
        await database.Database.ExecuteSqlAsync($"""
            INSERT INTO catalog.recognition_decisions
                (id, first_id, second_id, first_revision, second_revision, decision, algorithm,
                    scenario, actor, reason, status, changed_by, change_reason)
            VALUES ({id}, {pair.Left}, {pair.Right}, {pair.LeftRevision}, {pair.RightRevision}, {pair.Kind},
                {pair.Algorithm}, {pair.Scenario}, {pair.Actor}, {pair.Reason}, 'applied', {pair.Actor}, {pair.Reason})
            """, cancellationToken);
        if (automatic || pair.Relation)
            await store.RefreshGroupsAsync([pair.Left, pair.Right], cancellationToken);

        return await database.Database.SqlQuery<DecisionResult>($"""
            SELECT d.id AS "Id", d.status AS "Status", count(*)::int AS "GroupSize"
            FROM catalog.recognition_decisions d
            JOIN catalog.publications a ON a.track_id=d.first_id
            JOIN catalog.visible b ON b.recording_id=a.recording_id
            WHERE d.id={id} GROUP BY d.id
            """).SingleAsync(cancellationToken);
    }

    public async Task<int> SuspendAsync(string algorithm, string actor, string reason, CancellationToken cancellationToken)
    {
        await LockAsync(cancellationToken);
        var rows = await database.Database.SqlQuery<string>($"""
            UPDATE catalog.recognition_decisions
            SET status='suspended', changed_by={actor}, change_reason={reason}
            WHERE algorithm={algorithm} AND status IN ('applied','conflict')
            RETURNING first_id
            """).ToArrayAsync(cancellationToken);
        if (rows.Length != 0)
            await store.RefreshGroupsAsync(rows, cancellationToken);

        return rows.Length;
    }

    public async Task<bool> RollbackAsync(Guid id, string actor, string reason, CancellationToken cancellationToken)
    {
        await LockAsync(cancellationToken);
        var rows = await database.Database.SqlQuery<string>($"""
            UPDATE catalog.recognition_decisions
            SET status='rolled_back', changed_by={actor}, change_reason={reason}
            WHERE id={id} AND algorithm IS NOT NULL AND status IN ('applied','conflict','suspended')
            RETURNING first_id
            """).ToArrayAsync(cancellationToken);
        if (rows.Length != 0)
            await store.RefreshGroupsAsync(rows, cancellationToken);

        return rows.Length != 0;
    }

    private Task LockAsync(CancellationToken cancellationToken)
    {
        if (database.Database.CurrentTransaction == null)
            throw new InvalidOperationException("Изменение связей требует транзакции.");

        return store.LockAsync(cancellationToken);
    }

    private Task<bool> CurrentAsync(RecordingDecision pair, CancellationToken cancellationToken) =>
        database.Database.SqlQuery<bool>($"""
            SELECT count(*)=2 AS "Value" FROM recognition.contents
            WHERE (track_id,revision) IN (({pair.Left},{pair.LeftRevision}),({pair.Right},{pair.RightRevision}))
            """).SingleAsync(cancellationToken);

    private Task<bool> SeparatedAsync(RecordingDecision pair, CancellationToken cancellationToken) =>
        database.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT FROM catalog.effective_decisions d
                JOIN catalog.visible a ON a.track_id=d.first_id AND a.review_at IS NULL
                JOIN catalog.visible b ON b.track_id=d.second_id AND b.review_at IS NULL
                WHERE first_id={pair.Left} AND second_id={pair.Right} AND decision='different'
            ) AS "Value"
            """).SingleAsync(cancellationToken);

    private async Task<bool> CorrectAsync(RecordingDecision pair, CancellationToken cancellationToken)
    {
        var date = await database.Database.SqlQueryRaw<DateTimeOffset>("""
            SELECT clock_timestamp() AS "Value"
            """).SingleAsync(cancellationToken);
        var correction = new PairDecision(pair.Left, pair.Right, pair.Kind, date, pair.Reason, pair.Actor, Correct: true);
        try
        {
            return await importer.SaveAsync([correction], cancellationToken) == 1;
        }
        catch (InvalidDataException)
        {
            // Проверка графа завершилась до изменения первой строки.
            return false;
        }
    }

    private Task SupersedeAsync(RecordingDecision pair, CancellationToken cancellationToken) =>
        database.Database.ExecuteSqlAsync($"""
            UPDATE catalog.recognition_decisions
            SET status='superseded', blocked=false, changed_by={pair.Actor}, change_reason={pair.Reason}
            WHERE first_id={pair.Left} AND second_id={pair.Right}
                AND relation={pair.Relation} AND status <> 'superseded'
            """, cancellationToken);
}
