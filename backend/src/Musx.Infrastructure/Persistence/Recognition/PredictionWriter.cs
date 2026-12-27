using Microsoft.EntityFrameworkCore;
using Musx.Infrastructure.Persistence.Catalog;
using static Musx.Infrastructure.Persistence.Recognition.RecognitionSettings;

namespace Musx.Infrastructure.Persistence.Recognition;

public sealed class PredictionWriter
{
    private readonly AppDbContext database;
    private readonly CatalogStore catalog;
    private readonly RecordingDecisions decisions;
    private readonly RecognitionControl control;
    private readonly AnalysisQueue queue;

    public PredictionWriter(AppDbContext database, CatalogStore catalog, RecordingDecisions decisions,
        RecognitionControl control, AnalysisQueue queue)
    {
        this.database = database;
        this.catalog = catalog;
        this.decisions = decisions;
        this.control = control;
        this.queue = queue;
    }

    public Task<bool> EnabledAsync(AnalysisCard card, CancellationToken token)
    {
        var own = Prediction.ScenarioFor(card, card);
        var platform = own.Split('/')[1];

        return database.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM recognition.modes WHERE algorithm={Algorithm} AND mode<>'off'
                AND split_part(scenario,'/',2) IN ({platform},'cross')
                AND ({card.Kind}<>'mix' OR split_part(scenario,'/',1)='mix')) AS "Value"
            """).SingleAsync(token);
    }

    public Task<bool> EnabledAsync(string scenario, CancellationToken token) =>
        database.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM recognition.modes WHERE algorithm={Algorithm}
                AND scenario={scenario} AND mode<>'off') AS "Value"
            """).SingleAsync(token);

    public Task<Guid?> CursorAsync(AnalysisJob job, CancellationToken token) =>
        database.Database.SqlQuery<Guid?>($"""
            SELECT cursor_revision AS "Value" FROM recognition.jobs WHERE revision={job.Revision}
                AND cursor_generation={job.Generation} AND lease={job.Lease}
            """).SingleOrDefaultAsync(token);

    public Task CheckpointAsync(AnalysisJob job, Guid? cursor, CancellationToken token) =>
        database.Database.ExecuteSqlAsync($"""
            UPDATE recognition.jobs SET cursor_revision={cursor},cursor_generation={job.Generation}
            WHERE revision={job.Revision} AND lease={job.Lease}
            """, token);

    public async Task SaveAsync(AnalysisJob job, Prediction pair, CancellationToken token, AnalysisCard? candidate = null)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await catalog.LockAsync(token);
        if (!await queue.OwnsAsync(job, token, requireCurrent: true))
            return;

        if (candidate != null && !await database.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM recognition.jobs WHERE revision={candidate.Revision}
                    AND generation={candidate.Generation} FOR SHARE) AS "Value"
                """).SingleAsync(token))
            return;

        var mode = await database.Database.SqlQuery<RecognitionMode>($"""
            SELECT algorithm AS "Algorithm", scenario AS "Scenario", mode AS "Mode", allowed AS "Allowed"
            FROM recognition.modes WHERE algorithm={pair.Algorithm} AND scenario={pair.Scenario}
              AND mode<>'off' AND EXISTS (SELECT FROM recognition.contents WHERE revision={pair.A} AND track_id={pair.First})
              AND EXISTS (SELECT FROM recognition.contents WHERE revision={pair.B} AND track_id={pair.Second})
            """).SingleOrDefaultAsync(token);
        if (mode == null)
            return;

        var saved = await RecordAsync(pair, token);
        if (mode.Mode == "active")
            await ApplyAsync(saved, mode.Allowed, token);

        await transaction.CommitAsync(token);
    }

    private async Task<Prediction> RecordAsync(Prediction pair, CancellationToken token)
    {
        // Идентичный повтор не меняет ID контрольного примера или уже сохранённый ответ.
        var existing = await database.Database.SqlQuery<Guid?>($"""
            SELECT id AS "Value" FROM recognition.live WHERE first_revision={pair.A} AND second_revision={pair.B}
              AND algorithm={pair.Algorithm} AND scenario={pair.Scenario} AND outcome={pair.Outcome}
              AND reason={pair.Reason} AND confidence={pair.Confidence}
            """).SingleOrDefaultAsync(token);
        if (existing.HasValue)
            return pair with { Id = existing.Value };

        await database.Database.ExecuteSqlAsync($"""
            UPDATE recognition.predictions SET current=false WHERE first_revision={pair.A}
                AND second_revision={pair.B} AND algorithm={pair.Algorithm} AND current;
            INSERT INTO recognition.predictions(id,first_id,first_revision,second_id,second_revision,
                algorithm,scenario,outcome,confidence,reason)
            VALUES({pair.Id},{pair.First},{pair.A},{pair.Second},{pair.B},{pair.Algorithm},{pair.Scenario},
                {pair.Outcome},{pair.Confidence},{pair.Reason})
            """, token);

        return pair;
    }

    private async Task ApplyAsync(Prediction pair, string[] allowed, CancellationToken token)
    {
        var derived = pair.Outcome is "derivedA" or "derivedB";
        var kind = pair.Outcome switch
        {
            "same" when allowed.Contains("same") => "same",
            "different" or "derivedA" or "derivedB" when allowed.Contains("different") => "different",
            "conflict" when allowed.Contains("same") || allowed.Contains("different") => "review",
            _ => null
        };

        // Если новому виду решения ещё нет допуска, лишь приостанавливаем противоречащее ему автоподтверждение.
        if (kind == null && await ContradictsAsync(pair, token))
            kind = "review";

        if (kind != null)
            await DecideAsync(pair, kind, token);

        if (derived && allowed.Contains("source"))
        {
            var enabled = await database.Database.SqlQuery<bool>($"""
                SELECT mode='active' AS "Value" FROM recognition.modes
                WHERE algorithm={pair.Algorithm} AND scenario={pair.Scenario}
                """).SingleAsync(token);
            if (enabled)
                await DecideAsync(pair, pair.Outcome, token);
        }
    }

    private Task<bool> ContradictsAsync(Prediction pair, CancellationToken token) =>
        database.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM catalog.recognition_decisions
                WHERE first_id={pair.First} AND second_id={pair.Second} AND active AND algorithm IS NOT NULL
                AND ((decision='same' AND ({pair.Outcome} IN ('different','derivedA','derivedB','conflict')
                    OR (reason='verified-version-link' AND {pair.Outcome}='insufficient'
                        AND NOT EXISTS(SELECT FROM recognition.links WHERE (a,b) IN (({pair.A},{pair.B}),({pair.B},{pair.A}))))))
                OR (decision='different' AND {pair.Outcome}='same'))) AS "Value"
            """).SingleAsync(token);

    private async Task DecideAsync(Prediction pair, string kind, CancellationToken token)
    {
        var result = await decisions.ApplyAsync(pair.Decision(kind, "worker"), token);
        if (result.Status == "conflict")
        {
            await database.Database.ExecuteSqlAsync($"""
                INSERT INTO recognition.contradictions(id) VALUES({pair.Id}) ON CONFLICT DO NOTHING
                """, token);
        }

        await control.CheckAnomaliesAsync(pair.Algorithm, pair.Scenario, result.GroupSize, token);
    }
}
