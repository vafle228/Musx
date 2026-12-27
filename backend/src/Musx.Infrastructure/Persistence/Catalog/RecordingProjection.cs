using Microsoft.EntityFrameworkCore;
using Musx.Core.Catalog;

namespace Musx.Infrastructure.Persistence.Catalog;

internal static class RecordingProjection
{
    // Пересчитываем граф под блокировкой записи каталога. Учитываем и отложенные предложения:
    // при конфликте X с двумя группами ранее принятую связь с первой тоже нужно приостановить.
    public static async Task ResolveAsync(AppDbContext database, CancellationToken cancellationToken)
    {
        var proposals = await database.Database.SqlQueryRaw<AutomaticRule>("""
            SELECT d.id AS "Id", d.first_id AS "Left", d.second_id AS "Right",
                d.decision AS "Decision", d.status AS "Status", d.blocked AS "Blocked"
            FROM catalog.recognition_decisions d
            JOIN catalog.visible a ON a.track_id=d.first_id
            JOIN catalog.visible b ON b.track_id=d.second_id
            WHERE d.status <> 'superseded' AND d.algorithm IS NOT NULL AND NOT d.relation
            """).ToArrayAsync(cancellationToken);
        if (proposals.Length == 0)
            return;

        var manual = await database.Database.SqlQueryRaw<CatalogRule>("""
            SELECT d.first_id AS "Left", d.second_id AS "Right", d.decision AS "Decision"
            FROM catalog.latest d
            JOIN catalog.visible a ON a.track_id=d.first_id
            JOIN catalog.visible b ON b.track_id=d.second_id
            WHERE d.decision <> 'same' OR a.review_at IS NULL AND b.review_at IS NULL
            """).ToArrayAsync(cancellationToken);
        var conflicts = RecordingGroups.Conflicts(
            manual.Select(d => (d.Left, d.Right!, d.Decision == "same")).ToArray(),
            proposals.Select(d => (d.Id, d.Left, d.Right, d.Enabled && d.Decision == "same")));

        var changes = proposals.Select(d => (d.Id, d.Status, d.Blocked,
                Next: d.Enabled ? conflicts.Contains(d.Id) ? "conflict" : "applied" : d.Status,
                Block: d.Enabled ? conflicts.Contains(d.Id) && d.Decision == "same" : !conflicts.Contains(d.Id)))
            .Where(d => d.Status != d.Next || d.Blocked != d.Block).ToArray();
        if (changes.Length == 0)
            return;

        var ids = changes.Select(d => d.Id).ToArray();
        var statuses = changes.Select(d => d.Next).ToArray();
        var barriers = changes.Select(d => d.Block).ToArray();
        await database.Database.ExecuteSqlAsync($"""
            UPDATE catalog.recognition_decisions d
            SET status=x.status, blocked=x.blocked, changed_by='catalog',
                change_reason=CASE WHEN x.status='conflict' THEN 'Противоречие между группами'
                    ELSE 'Пересмотр связей группы' END
            FROM unnest({ids}, {statuses}, {barriers}) AS x(id, status, blocked)
            WHERE d.id=x.id
            """, cancellationToken);
    }

    public static Task UpdateRelationsAsync(AppDbContext database, CancellationToken cancellationToken) =>
        database.Database.ExecuteSqlRawAsync("""
            -- Родство не должно пережить отзыв допуска к разделению именно этой пары.
            UPDATE catalog.recognition_decisions r SET status='suspended', changed_by='catalog',
                change_reason='Отозвано разделение записей'
            WHERE r.active AND r.relation AND NOT EXISTS (
                SELECT FROM catalog.effective_decisions s
                JOIN catalog.visible a ON a.track_id=s.first_id AND a.review_at IS NULL
                JOIN catalog.visible b ON b.track_id=s.second_id AND b.review_at IS NULL
                WHERE (s.first_id, s.second_id)=(r.first_id, r.second_id) AND s.decision='different');

            DELETE FROM catalog.originals o WHERE o.decision_id IS NOT NULL AND NOT EXISTS (
                SELECT FROM catalog.recognition_decisions d
                JOIN catalog.publications a ON a.track_id=d.first_id
                JOIN catalog.publications b ON b.track_id=d.second_id
                WHERE d.id=o.decision_id AND d.active
                    AND (d.decision='derivedA' AND (a.recording_id,b.recording_id)=(o.recording_id,o.original_id)
                        OR d.decision='derivedB' AND (b.recording_id,a.recording_id)=(o.recording_id,o.original_id)));
            INSERT INTO catalog.originals (recording_id, original_id, decision_id)
            SELECT CASE WHEN d.decision='derivedA' THEN a.recording_id ELSE b.recording_id END,
                   CASE WHEN d.decision='derivedA' THEN b.recording_id ELSE a.recording_id END, d.id
            FROM catalog.recognition_decisions d
            JOIN catalog.publications a ON a.track_id=d.first_id
            JOIN catalog.publications b ON b.track_id=d.second_id
            WHERE d.active AND d.decision IN ('derivedA','derivedB') AND a.recording_id <> b.recording_id
            ON CONFLICT DO NOTHING;

            DELETE FROM catalog.recording_works w WHERE w.decision_id IS NOT NULL AND NOT EXISTS (
                SELECT FROM catalog.recognition_decisions d
                JOIN catalog.publications p ON p.track_id IN (d.first_id,d.second_id)
                WHERE d.id=w.decision_id AND d.active AND w.recording_id=p.recording_id);
            INSERT INTO catalog.works (id,title)
            SELECT d.id, p.title FROM catalog.recognition_decisions d
            JOIN catalog.publications p ON p.track_id=d.first_id
            WHERE d.active AND d.decision='work' ON CONFLICT DO NOTHING;
            INSERT INTO catalog.recording_works (work_id,recording_id,decision_id)
            SELECT d.id,p.recording_id,d.id FROM catalog.recognition_decisions d
            JOIN catalog.publications p ON p.track_id IN (d.first_id,d.second_id)
            WHERE d.active AND d.decision='work' ON CONFLICT DO NOTHING;
            """, cancellationToken);
}
