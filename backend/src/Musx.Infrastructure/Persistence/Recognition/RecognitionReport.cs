using Microsoft.EntityFrameworkCore;
using static Musx.Infrastructure.Persistence.Recognition.RecognitionSettings;

namespace Musx.Infrastructure.Persistence.Recognition;

public sealed class RecognitionReport
{
    private const int HistoryPageSize = 200;
    private readonly AppDbContext database;
    private readonly RecognitionControl control;

    public RecognitionReport(AppDbContext database, RecognitionControl control)
    {
        this.database = database;
        this.control = control;
    }

    public Task<AnalysisStatistics> StatisticsAsync(CancellationToken token) =>
        database.Database.SqlQuery<AnalysisStatistics>($"""
            WITH totals AS (
                SELECT count(*) AS n,count(DISTINCT recording_id) AS recordings,
                    coalesce(sum(c.covered_ms)::float8/nullif(sum(p.duration_ms),0),0) AS coverage
                FROM catalog.visible p JOIN recognition.contents USING(track_id)
                LEFT JOIN recognition.coverage c ON c.revision=contents.revision AND c.algorithm={Algorithm}
            )
            SELECT n AS "Publications",recordings AS "Recordings",n-recordings AS "Copies",
                coalesce(heartbeat>now()-interval '15 seconds',false) AS "WorkerOnline",paused AS "Paused",
                (SELECT count(*) FROM recognition.jobs WHERE state IN ('ready','running')) AS "Queued",
                processed AS "Processed",(SELECT count(*) FROM recognition.jobs WHERE state='failed') AS "Failed",
                lost AS "Lost",per_minute AS "PerMinute",coverage::float8 AS "Coverage"
            FROM recognition.worker CROSS JOIN totals
            """).SingleAsync(token);

    public Task<AnalysisError[]> ErrorsAsync(CancellationToken token) =>
        database.Database.SqlQueryRaw<AnalysisError>("""
            SELECT track_id AS "TrackId",error AS "Reason" FROM recognition.jobs
            JOIN recognition.contents USING(revision) WHERE state='failed' ORDER BY due LIMIT 100
            """).ToArrayAsync(token);

    public Task<RecordingHistory[]> HistoryAsync(bool history, int offset, CancellationToken token) =>
        database.Database.SqlQuery<RecordingHistory>($"""
            SELECT id AS "Id",at AS "At",actor AS "Actor",action AS "Action",algorithm AS "Algorithm",
                scenario AS "Scenario",reason AS "Reason",false AS "Reversible" FROM recognition.events e
            WHERE e.action NOT IN ('plan','regression') OR NOT EXISTS (
                SELECT FROM recognition.trials t WHERE t.algorithm=e.algorithm AND t.scenario=e.scenario
                    AND t.current AND t.evaluate_at>now())
            UNION ALL
            SELECT d.id,h.at,h.actor,d.decision||' · '||h.status||' · '||d.first_id||' / '||d.second_id,
                d.algorithm,d.scenario,h.reason,d.algorithm IS NOT NULL AND d.status=h.status
                    AND d.status IN ('applied','conflict','suspended')
            FROM catalog.recognition_history h JOIN catalog.recognition_decisions d ON d.id=h.id
            WHERE {history}
            ORDER BY "At" DESC,"Id","Action" LIMIT {HistoryPageSize} OFFSET {offset}
            """).ToArrayAsync(token);

    public async Task<ScenarioReport[]> ScenariosAsync(CancellationToken token)
    {
        var rows = await database.Database.SqlQueryRaw<ScenarioTotals>("""
            WITH recall AS (
                SELECT r.algorithm,r.scenario,count(*) FILTER(WHERE p.outcome='same')::float8/count(*) AS ratio
                FROM recognition.reference_copies r
                LEFT JOIN recognition.live p USING(algorithm,scenario,first_revision,second_revision)
                WHERE r.sufficient GROUP BY r.algorithm,r.scenario
            ), participants AS (
                SELECT algorithm,scenario,first_revision AS revision FROM recognition.live
                UNION SELECT algorithm,scenario,second_revision FROM recognition.live
            ), sound AS (
                SELECT v.algorithm,v.scenario,
                    coalesce(sum(c.covered_ms),0)::float8/nullif(sum(p.duration_ms),0) AS ratio
                FROM participants v JOIN recognition.contents i USING(revision)
                JOIN catalog.publications p USING(track_id)
                LEFT JOIN recognition.coverage c USING(algorithm,revision)
                GROUP BY v.algorithm,v.scenario
            )
            SELECT m.algorithm AS "Algorithm",m.scenario AS "Scenario",mode AS "Mode",allowed AS "Allowed",
                recall.ratio AS "Recall",sound.ratio AS "Coverage",
                count(*) FILTER(WHERE p.outcome='conflict') AS "Conflicts",
                count(*) FILTER(WHERE p.outcome='insufficient') AS "Insufficient"
            FROM recognition.modes m LEFT JOIN recognition.live p USING(algorithm,scenario)
            LEFT JOIN recall USING(algorithm,scenario)
            LEFT JOIN sound USING(algorithm,scenario)
            GROUP BY m.algorithm,m.scenario,recall.ratio,sound.ratio ORDER BY m.algorithm,m.scenario
            """).ToArrayAsync(token);
        var trials = (await control.TrialsAsync(token)).ToLookup(trial => (trial.Algorithm, trial.Scenario));

        return rows.Select(row => new ScenarioReport(row.Algorithm, row.Scenario, row.Mode, row.Allowed,
            RecognitionControl.Evaluate(trials[(row.Algorithm, row.Scenario)]), row.Recall, row.Coverage, row.Conflicts,
            row.Insufficient)).ToArray();
    }
}
