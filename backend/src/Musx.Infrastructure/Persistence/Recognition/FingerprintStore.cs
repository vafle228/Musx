using Microsoft.EntityFrameworkCore;
using Musx.Core.Recognition;
using Musx.Infrastructure.Persistence.Catalog;
using static Musx.Infrastructure.Persistence.Recognition.RecognitionSettings;

namespace Musx.Infrastructure.Persistence.Recognition;

public sealed class FingerprintStore
{
    // Одно окно занимает 28 байт на диске и около 270 байт с массивом double в памяти.
    // Из 1 ГиБ Worker оставляем место для двух профилей, их временных шкал, декодера и очереди.
    private const int MaxProfileBytes = 16 * 1024 * 1024;
    private readonly AppDbContext database;
    private readonly AnalysisQueue queue;
    private readonly CatalogStore catalog;

    public FingerprintStore(AppDbContext database, AnalysisQueue queue, CatalogStore catalog)
    {
        this.database = database;
        this.queue = queue;
        this.catalog = catalog;
    }

    public Task<AnalysisCard?> CardAsync(Guid revision, CancellationToken token) =>
        database.Database.SqlQuery<AnalysisCard>($"""
            SELECT c.track_id AS "TrackId", c.revision AS "Revision", p.kind AS "Kind", p.version AS "Version",
                p.title AS "Title", p.artist AS "Artist", p.duration_ms AS "Duration", p.previous AS "Previous",
                ARRAY(SELECT DISTINCT unnest(a.aliases || ARRAY[a.name]) FROM catalog.artists a
                      JOIN catalog.credits cr ON cr.artist_id=a.id
                      JOIN catalog.recordings r ON r.id=cr.recording_id WHERE r.origin=c.track_id) AS "Aliases",
                c.external_id AS "ExternalId", j.generation AS "Generation", c.content_changed AS "ContentChanged"
            FROM recognition.contents c JOIN catalog.visible p USING(track_id)
            JOIN recognition.jobs j USING(revision) WHERE c.revision={revision}
            """).SingleOrDefaultAsync(token);

    public async Task<RecordingProfile?> ProfileAsync(AnalysisCard card, CancellationToken token)
    {
        // Проверка и чтение видят один снимок. Не передаём bytea за пределами лимита,
        // включая повторно проверенные участки с отличающимися границами.
        var data = database.Database.SqlQuery<byte[]?>($"""
            SELECT CASE WHEN (
                SELECT sum(octet_length(data)) FROM recognition.fingerprints
                WHERE revision={card.Revision} AND algorithm={Algorithm}
            ) <= {MaxProfileBytes} THEN data END
            FROM recognition.fingerprints WHERE revision={card.Revision} AND algorithm={Algorithm}
            ORDER BY start_ms,end_ms DESC
            """).AsAsyncEnumerable();
        var fragments = new List<AudioFingerprint>();
        await foreach (var bytes in data.WithCancellation(token))
        {
            if (bytes == null)
                return null;

            fragments.Add(AudioFingerprint.Decode(bytes));
        }

        return card.Profile(fragments.ToArray());
    }

    public Task<MatchCandidate[]> CandidatesAsync(AnalysisCard card, int[] keys, Guid? cursor, int limit, CancellationToken token)
    {
        return database.Database.SqlQuery<MatchCandidate>($"""
            WITH previous_matches AS (
                SELECT second_revision AS revision FROM recognition.predictions
                    WHERE first_revision={card.Revision} AND current
                UNION ALL SELECT first_revision FROM recognition.predictions
                    WHERE second_revision={card.Revision} AND current
                UNION ALL SELECT second_revision FROM catalog.recognition_decisions
                    WHERE first_id={card.TrackId} AND first_revision={card.Revision} AND status IN ('applied','conflict')
                UNION ALL SELECT first_revision FROM catalog.recognition_decisions
                    WHERE second_id={card.TrackId} AND second_revision={card.Revision} AND status IN ('applied','conflict')
            ), hits AS (
                SELECT b AS revision,true AS direct FROM recognition.links WHERE a={card.Revision}
                UNION ALL SELECT a,true FROM recognition.links WHERE b={card.Revision}
                UNION ALL SELECT revision,false FROM recognition.contents WHERE external_id={card.ExternalId}
                UNION ALL SELECT revision,false FROM recognition.fingerprints
                    WHERE algorithm={Algorithm} AND keys && {keys}
                UNION ALL SELECT c.revision,false FROM catalog.publications p
                    JOIN recognition.contents c USING(track_id)
                    WHERE lower(p.title) % lower({card.Title})
                       OR recognition.names(p.title,p.previous,p.artist)
                          && recognition.names({card.Title},{card.Previous},{card.Artist})
                UNION ALL SELECT revision,false FROM previous_matches
            )
            SELECT revision AS "Revision", bool_or(direct) AS "Direct",
                revision IN (SELECT revision FROM previous_matches) AS "PreviouslyMatched"
            FROM hits WHERE revision<>{card.Revision} AND revision>{cursor ?? Guid.Empty}
            GROUP BY revision ORDER BY revision LIMIT {limit}
            """).ToArrayAsync(token);
    }

    private async Task<bool> ContentChangedAsync(Guid revision, AudioFingerprint fragment, CancellationToken token)
    {
        var previous = database.Database.SqlQuery<byte[]>($"""
            SELECT data FROM recognition.fingerprints WHERE revision={revision}
            AND algorithm={Algorithm} AND start_ms<{fragment.EndMs} AND end_ms>{fragment.StartMs}
            """).AsAsyncEnumerable();
        await foreach (var bytes in previous.WithCancellation(token))
        {
            if (AudioFingerprint.ContentChanged(AudioFingerprint.Decode(bytes), fragment))
                return true;
        }

        return false;
    }

    public async Task<bool> SaveAsync(AnalysisJob job, AudioFingerprint fragment, CancellationToken token)
    {
        var changed = await ContentChangedAsync(job.Revision, fragment, token);
        var data = fragment.Encode();
        var keys = fragment.Keys;

        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await catalog.LockAsync(token);
        if (!await queue.OwnsAsync(job, token))
            return false;

        var disputed = await database.Database.SqlQuery<bool>($"""
            SELECT content_changed AS "Value" FROM recognition.contents WHERE revision={job.Revision}
            """).SingleAsync(token);
        if (disputed)
            return false;

        if (changed)
        {
            // Не смешиваем два варианта звука до новой публичной ревизии. Решение о каждой
            // затронутой паре принимает PredictionWriter с учётом режима её сценария.
            await database.Database.ExecuteSqlAsync($"""
                UPDATE recognition.contents SET content_changed=true WHERE revision={job.Revision};
                DELETE FROM recognition.fingerprints WHERE revision={job.Revision} AND algorithm={Algorithm}
                """, token);
            await queue.ScheduleAsync(job.Revision, job.TrackId, token);
            await transaction.CommitAsync(token);

            return false;
        }

        await database.Database.ExecuteSqlAsync($"""
            INSERT INTO recognition.fingerprints(revision,algorithm,start_ms,end_ms,keys,data)
            VALUES({job.Revision},{Algorithm},{fragment.StartMs},{fragment.EndMs},{keys},{data})
            ON CONFLICT DO NOTHING
            """, token);

        await transaction.CommitAsync(token);
        return true;
    }
}
