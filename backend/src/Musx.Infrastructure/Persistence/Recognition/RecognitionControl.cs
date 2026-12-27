using Microsoft.EntityFrameworkCore;
using Musx.Core.Evaluation;
using Musx.Infrastructure.Persistence.Catalog;

namespace Musx.Infrastructure.Persistence.Recognition;

public sealed class RecognitionControl
{
    private static readonly string[] Kinds = ["same", "different", "source"];
    private readonly AppDbContext database;
    private readonly RecordingDecisions decisions;

    public RecognitionControl(AppDbContext database, RecordingDecisions decisions)
    {
        this.database = database;
        this.decisions = decisions;
    }

    public async Task<DecisionQuality[]> ResultsAsync(string algorithm, string scenario, CancellationToken token) =>
        Evaluate(await TrialsAsync(token, algorithm, scenario));

    internal Task<TrialResult[]> TrialsAsync(CancellationToken token, string? algorithm = null, string? scenario = null)
    {
        // Считаем одно решение на семейство. Несогласие двух независимых проверяющих остаётся неопределённым.
        return database.Database.SqlQuery<TrialResult>($"""
            WITH answers AS (
                SELECT t.id,t.algorithm,t.scenario,t.kind,t.planned,t.evaluate_at,t.regression_report,s.prediction,p.outcome,
                    CASE WHEN count(DISTINCT l.answer)=1 THEN min(l.answer) END AS answer
                FROM recognition.trials t
                JOIN recognition.sample s ON s.trial=t.id
                JOIN recognition.predictions p ON p.id=s.prediction
                LEFT JOIN recognition.labels l ON l.prediction=p.id AND l.independent AND l.answer<>'unknown'
                    AND l.saved_at BETWEEN t.created_at AND t.evaluate_at
                WHERE t.current AND t.evaluate_at<=now() AND ({algorithm}::text IS NULL OR t.algorithm={algorithm})
                    AND ({scenario}::text IS NULL OR t.scenario={scenario})
                GROUP BY t.id,s.prediction,p.id
            )
            SELECT algorithm AS "Algorithm",scenario AS "Scenario",kind AS "Kind",
                planned AS "Planned",count(answer)::int AS "Count",
                count(*) FILTER (WHERE answer IS NOT NULL AND NOT (CASE WHEN kind='different'
                    THEN answer IN ('different','derivedA','derivedB','work') ELSE answer=outcome END))::int AS "Errors",
                count(*) FILTER (WHERE answer IS NULL)::int AS "Unknown",
                evaluate_at<=now() AND nullif(trim(regression_report),'') IS NOT NULL AS "Finished"
            FROM answers GROUP BY id,algorithm,scenario,kind,planned,evaluate_at,regression_report
            """).ToArrayAsync(token);
    }

    internal static DecisionQuality[] Evaluate(IEnumerable<TrialResult> rows) =>
        Kinds.Select(kind => rows.FirstOrDefault(row => row.Kind == kind) is { } result
            ? DecisionQuality.Evaluate(kind, result.Planned, result.Count, result.Errors, result.Unknown, result.Finished)
            : DecisionQuality.Evaluate(kind, 0, 0, 0, 0, false)).ToArray();

    public async Task<bool> SetAsync(RecognitionMode request, string actor, string reason, CancellationToken token)
    {
        if (request.Mode is not ("active" or "observe" or "off") ||
            (request.Mode == "active") != (request.Allowed.Length > 0))
            return false;

        if (request.Mode == "active")
        {
            var quality = await ResultsAsync(request.Algorithm, request.Scenario, token);
            if (request.Allowed.Except(quality.Where(q => q.Eligible).Select(q => q.Kind)).Any())
                return false;
        }

        var changed = await database.Database.ExecuteSqlAsync($"""
            UPDATE recognition.modes SET mode={request.Mode},allowed={request.Allowed}
            WHERE algorithm={request.Algorithm} AND scenario={request.Scenario}
            """, token);
        if (changed == 0)
            return false;

        await LogAsync(actor, request.Mode + " " + string.Join(",", request.Allowed), request.Algorithm,
            request.Scenario, reason, token);
        return true;
    }

    public async Task<bool> SuspendAsync(string algorithm, string actor, string reason, CancellationToken token)
    {
        var changed = await database.Database.ExecuteSqlAsync($"""
            UPDATE recognition.modes SET mode='observe',allowed=ARRAY[]::text[]
            WHERE algorithm={algorithm} AND mode<>'off'
            """, token);
        var suspended = await decisions.SuspendAsync(algorithm, actor, reason, token);
        if (changed == 0 && suspended == 0)
            return false;

        await LogAsync(actor, "suspend", algorithm, "*", reason, token);
        return true;
    }

    public Task LogAsync(string actor, string action, string? algorithm, string scenario, string reason,
        CancellationToken token) =>
        database.Database.ExecuteSqlAsync($"""
            INSERT INTO recognition.events(actor,action,algorithm,scenario,reason)
            VALUES ({actor},{action},{algorithm},{scenario},{reason})
            """, token);

    public async Task CheckAnomaliesAsync(string algorithm, string scenario, int groupSize, CancellationToken token)
    {
        var reason = await database.Database.SqlQuery<string?>($"""
            SELECT CASE
                WHEN {groupSize} > coalesce(a.max_members,20) THEN 'Аномальный размер группы'
                WHEN (SELECT count(*) FROM catalog.recognition_decisions d
                    WHERE d.algorithm=m.algorithm AND d.scenario=m.scenario AND decision='same'
                    AND decided_at > now()-interval '1 hour') >= coalesce(a.max_merges,50)
                    THEN 'Всплеск объединений'
                WHEN (SELECT count(*) FROM recognition.contradictions c JOIN recognition.predictions p USING(id)
                    WHERE p.algorithm=m.algorithm AND p.scenario=m.scenario AND c.at>now()-interval '1 hour')
                    >= coalesce(a.max_conflicts,3) THEN 'Противоречия с ручными решениями'
                WHEN (SELECT count(DISTINCT l.prediction) FROM recognition.labels l
                    JOIN recognition.predictions p ON p.id=l.prediction
                    WHERE p.algorithm=m.algorithm AND p.scenario=m.scenario
                    AND l.independent AND l.answer<>'unknown' AND l.saved_at>now()-interval '1 day'
                    AND ((p.outcome='same' AND l.answer<>'same') OR (p.outcome='different' AND l.answer='same')
                        OR (p.outcome IN ('derivedA','derivedB') AND l.answer<>p.outcome)))
                    >= coalesce(a.max_errors,2) THEN 'Снижение точности на проверенных парах'
                END AS "Value"
            FROM recognition.modes m LEFT JOIN recognition.alerts a USING(algorithm,scenario)
            WHERE m.algorithm={algorithm} AND m.scenario={scenario} AND m.mode='active'
            """).SingleOrDefaultAsync(token);

        if (reason != null)
            await SetAsync(new RecognitionMode(algorithm, scenario, "observe", []), "monitor", reason, token);
    }
}
