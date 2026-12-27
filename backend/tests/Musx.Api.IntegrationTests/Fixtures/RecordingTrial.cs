using Microsoft.EntityFrameworkCore;
using Musx.Infrastructure.Persistence;

namespace Musx.Api.IntegrationTests.Fixtures;

// Моделируем завершение контроля только в тестовой БД. Эти ответы не измеряют качество алгоритма.
internal static class RecordingTrial
{
    public static async Task<Guid> PlanAsync(AppDbContext db, string algorithm, string tag, Guid reviewer,
        string kind, string outcome, int size)
    {
        await db.Database.ExecuteSqlAsync($"""
            WITH data AS (
                SELECT n, 's'||substr(md5({tag}||n),1,10) AS a,
                    't'||substr(md5({tag}||n),1,10) AS b FROM generate_series(1,{size}) n
            ), items AS (SELECT a AS id,n FROM data UNION ALL SELECT b,n FROM data),
            rec AS (INSERT INTO catalog.recordings(origin) SELECT id FROM items RETURNING id,origin),
            families AS (
                INSERT INTO recognition.families SELECT id,{tag}||n,'control' FROM items
            )
            INSERT INTO catalog.publications(track_id,recording_id,title,artist,duration_ms,kind,observed_at,public_at)
                SELECT origin,id,'Example','Test',5000,'music',now(),now() FROM rec;
            INSERT INTO recognition.predictions(first_id,second_id,first_revision,second_revision,algorithm,
                scenario,outcome,confidence,reason)
            SELECT a.track_id,b.track_id,a.revision,b.revision,{algorithm},'music/youtube',{outcome},1,'test'
            FROM recognition.families x JOIN recognition.families y USING(family)
            JOIN recognition.contents a ON a.track_id=x.track_id JOIN recognition.contents b ON b.track_id=y.track_id
            WHERE x.family LIKE {tag + "%"} AND x.track_id COLLATE "C" < y.track_id COLLATE "C";
            UPDATE recognition.families SET family=family||'-other'
                WHERE family={tag + "1"} AND track_id LIKE 't%';
            CALL recognition.plan_trial({algorithm},'music/youtube',{kind},{size},now()+interval '1 day');
            INSERT INTO recognition.labels(prediction,reviewer,answer,independent)
                SELECT s.prediction,{reviewer},{outcome},true FROM recognition.sample s
                JOIN recognition.trials t ON s.trial=t.id
                WHERE t.algorithm={algorithm} AND t.scenario='music/youtube' AND t.kind={kind} AND t.current
            """);
        return await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM recognition.trials
            WHERE algorithm={algorithm} AND scenario='music/youtube' AND kind={kind} AND current
            """).SingleAsync();
    }

    public static async Task FinishAsync(AppDbContext db, Guid trial)
    {
        // Целиком переносим синтетический прогон в прошлое. Часы Docker могут сдвинуться между запросами.
        await db.Database.ExecuteSqlAsync($"""
            UPDATE recognition.trials SET created_at=now()-interval '3 days', evaluate_at=now()-interval '1 day'
            WHERE id={trial};
            UPDATE recognition.labels SET saved_at=now()-interval '2 days'
            WHERE prediction IN (SELECT prediction FROM recognition.sample WHERE trial={trial})
            """);
    }
}
