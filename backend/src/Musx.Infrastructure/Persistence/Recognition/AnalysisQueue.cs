using Microsoft.EntityFrameworkCore;

namespace Musx.Infrastructure.Persistence.Recognition;

public sealed class AnalysisQueue
{
    private readonly AppDbContext database;

    public AnalysisQueue(AppDbContext database)
    {
        this.database = database;
    }

    public Task<Guid?> RevisionAsync(string id, DateTimeOffset observedAt, CancellationToken token)
    {
        // Как и при загрузке карточки из JSON, округление до микросекунд выполняет сам PostgreSQL.
        var instant = observedAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        return database.Database.SqlQuery<Guid?>($"""
            SELECT revision AS "Value" FROM recognition.contents WHERE track_id={id} AND since <= {instant}::timestamptz
            """).SingleOrDefaultAsync(token);
    }

    public async Task<bool> ScheduleAsync(Guid revision, string id, CancellationToken token) =>
        await database.Database.ExecuteSqlAsync($"""
            UPDATE recognition.jobs j SET generation=generation+1, attempts=0, error=NULL, priority=2,
                state=CASE WHEN state='running' THEN 'running' ELSE 'ready' END,
                due=CASE WHEN state='running' THEN due ELSE now() END,
                queued_at=CASE WHEN state='waiting' THEN now() ELSE queued_at END
            FROM recognition.contents c WHERE c.revision={revision} AND c.track_id={id} AND j.revision=c.revision
            """, token) == 1;

    public Task RegisterVersionAsync(CancellationToken token) =>
        database.Database.ExecuteSqlAsync($"""CALL recognition.register_version({RecognitionSettings.Algorithm})""", token);

    public async Task<AnalysisJob?> ClaimAsync(CancellationToken token)
    {
        // Через две минуты после сбоя другой процесс заберёт задание. Старый результат уже не пройдёт сверку.
        var rows = await database.Database.SqlQueryRaw<AnalysisJob>("""
            WITH candidate AS (
                SELECT revision FROM recognition.jobs
                WHERE state IN ('ready','running') AND due <= now()
                ORDER BY (queued_at AT TIME ZONE 'UTC') - priority * interval '10 seconds',revision
                LIMIT 1 FOR UPDATE SKIP LOCKED
            )
            UPDATE recognition.jobs j SET state='running', lease=gen_random_uuid(), due=now()+interval '2 minutes'
            FROM candidate q JOIN recognition.contents c USING(revision) WHERE j.revision=q.revision
            RETURNING j.revision AS "Revision", c.track_id AS "TrackId", j.lease AS "Lease",
                j.generation AS "Generation", j.attempts AS "Attempts"
            """).ToArrayAsync(token);

        return rows.SingleOrDefault();
    }

    public Task<bool> OwnsAsync(AnalysisJob job, CancellationToken token, bool requireCurrent = false) =>
        database.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM recognition.jobs WHERE revision={job.Revision}
                AND lease={job.Lease} AND due > clock_timestamp()
                AND (NOT {requireCurrent} OR generation={job.Generation}) FOR UPDATE) AS "Value"
            """).SingleAsync(token);

    public Task FinishAsync(AnalysisJob job, bool more, CancellationToken token) =>
        database.Database.ExecuteSqlAsync($"""
            WITH finished AS (
                UPDATE recognition.jobs SET lease=NULL, attempts=0, error=NULL, queued_at=now(), due=now(),
                    priority=CASE WHEN {more} OR generation<>{job.Generation} THEN 2 ELSE 0 END,
                    state=CASE WHEN {more} OR generation<>{job.Generation} THEN 'ready' ELSE 'waiting' END
                WHERE revision={job.Revision} AND lease={job.Lease} RETURNING 1
            )
            UPDATE recognition.worker SET processed=processed+1 WHERE EXISTS(SELECT FROM finished)
            """, token);

    public Task ReleaseAsync(AnalysisJob job, CancellationToken token) =>
        database.Database.ExecuteSqlAsync($"""
            UPDATE recognition.jobs SET lease=NULL, state='ready',due=now()
            WHERE revision={job.Revision} AND lease={job.Lease}
            """, token);

    public Task FailAsync(AnalysisJob job, bool damaged, CancellationToken token)
    {
        var retry = !damaged && job.Attempts < RecognitionSettings.RetryLimit;
        var delaySeconds = 1 << Math.Min(RecognitionSettings.RetryLimit, job.Attempts);
        var reason = damaged ? "Повреждённые данные" : "Не удалось выполнить анализ";

        return database.Database.ExecuteSqlAsync($"""
            UPDATE recognition.jobs SET lease=NULL,
                state=CASE WHEN generation<>{job.Generation} OR {retry} THEN 'ready' ELSE 'failed' END,
                error=CASE WHEN generation={job.Generation} THEN {reason} END,
                attempts=CASE WHEN generation={job.Generation} THEN attempts+1 ELSE 0 END,
                due=CASE WHEN generation<>{job.Generation} THEN now() ELSE now()+{delaySeconds}*interval '1 second' END
            WHERE revision={job.Revision} AND lease={job.Lease}
            """, token);
    }

    public Task HeartbeatAsync(bool paused, int speed, long lost, CancellationToken token) =>
        database.Database.ExecuteSqlAsync($"""
            UPDATE recognition.worker SET heartbeat=now(), paused={paused}, per_minute={speed}, lost=lost+{lost}
            """, token);
}
