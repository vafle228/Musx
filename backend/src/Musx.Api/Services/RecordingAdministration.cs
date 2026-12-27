using Musx.Api.Exceptions;
using Musx.Api.Filters;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Infrastructure.Persistence;
using Musx.Infrastructure.Persistence.Catalog;
using Musx.Infrastructure.Persistence.Recognition;

namespace Musx.Api.Services;

public sealed class RecordingAdministration
{
    private readonly AppDbContext database;
    private readonly AccountSession session;
    private readonly AdministratorSession administrator;
    private readonly ReviewStore reviews;
    private readonly RecognitionControl control;
    private readonly RecordingDecisions decisions;
    private readonly RecognitionReport report;
    private readonly FragmentRelay relay;
    private readonly FingerprintStore cards;
    private readonly AnalysisQueue queue;

    public RecordingAdministration(AppDbContext database, AccountSession session, AdministratorSession administrator,
        ReviewStore reviews, RecognitionControl control, RecordingDecisions decisions,
        RecognitionReport report, FragmentRelay relay, FingerprintStore cards, AnalysisQueue queue)
    {
        this.database = database;
        this.session = session;
        this.administrator = administrator;
        this.reviews = reviews;
        this.control = control;
        this.decisions = decisions;
        this.report = report;
        this.relay = relay;
        this.cards = cards;
        this.queue = queue;
    }

    public async Task<RecognitionDashboard> DashboardAsync(bool history, int offset, CancellationToken token)
    {
        var stats = await report.StatisticsAsync(token);
        var errors = await report.ErrorsAsync(token);
        var scenarios = await report.ScenariosAsync(token);
        var entries = await HistoryAsync(history, offset, token);

        return new RecognitionDashboard(stats.Publications, stats.Recordings, stats.Copies, stats.WorkerOnline,
            stats.Paused, stats.Queued, stats.Processed, stats.Failed, stats.Lost + relay.Lost, stats.PerMinute,
            stats.Coverage, errors, scenarios, entries);
    }

    private async Task<RecordingHistory[]> HistoryAsync(bool history, int offset, CancellationToken token)
    {
        if (!history)
            return await report.HistoryAsync(false, offset, token);

        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await AuthorizeAsync(token);
        var rows = await report.HistoryAsync(true, offset, token);
        await reviews.ExposeHistoryAsync(rows.Select(row => row.Id).Distinct().ToArray(), session.Id, token);
        await transaction.CommitAsync(token);

        return rows;
    }

    public async Task<ReviewProgress> NextAsync(bool review, bool skipped, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await AuthorizeAsync(token);
        var counts = await reviews.CountsAsync(session.Id, token);
        var current = await reviews.NextAsync(session.Id, review, skipped, token);
        ReviewPair? pair = null;
        if (current != null)
        {
            var a = await cards.CardAsync(current.A, token);
            var b = await cards.CardAsync(current.B, token);
            if (a != null && b != null)
            {
                var prediction = review ? new ReviewPrediction(current.Outcome, current.Confidence, current.Reason) : null;
                pair = new ReviewPair(current.Id, Card(a), Card(b), prediction);
            }
        }

        await transaction.CommitAsync(token);
        return new ReviewProgress(counts.Total, counts.Completed, counts.Skipped, pair);
    }

    private static ReviewCard Card(AnalysisCard card) =>
        new(card.TrackId, card.Title, card.Artist, card.Duration, card.Version);

    public async Task LabelAsync(PairLabel request, CancellationToken token)
    {
        if (request.Answer is not ("same" or "different" or "derivedA" or "derivedB" or "work" or "unknown")
            || request.Answer == "unknown" && (request.Manual || string.IsNullOrWhiteSpace(request.Comment))
            || request.Treatment?.Length > 120 || request.Comment?.Length > 2000)
            throw new ApiException(ApiErrors.InvalidRequest);

        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await AuthorizeAsync(token);
        var pair = await reviews.FindAsync(request.Id, token, allowPinned: !request.Manual)
            ?? throw new ApiException(ApiErrors.RecognitionConflict);
        if (request.Manual)
        {
            await reviews.ExposeAsync(pair, session.Id, token);
            var reason = string.IsNullOrWhiteSpace(request.Comment) ? "Ручная проверка" : request.Comment;
            var decision = pair.Decision(request.Answer, session.Id.ToString(), true, reason);
            if (decision.Relation)
                await ApplyAsync(decision with { Kind = "different" }, token);

            await ApplyAsync(decision, token);
        }
        else
        {
            if (!await reviews.LabelAsync(pair, session.Id, request.Answer, request.Treatment, request.Comment, token))
                throw new ApiException(ApiErrors.RecognitionConflict);

            await control.CheckAnomaliesAsync(pair.Algorithm, pair.Scenario, 0, token);
        }

        await transaction.CommitAsync(token);
    }

    private async Task ApplyAsync(RecordingDecision decision, CancellationToken token)
    {
        var result = await decisions.ApplyAsync(decision, token);
        if (result.Status is not ("applied" or "duplicate"))
            throw new ApiException(ApiErrors.RecognitionConflict);
    }

    public async Task ExecuteAsync(RecordingAction action, CancellationToken token)
    {
        if (action.Reason?.Length > 2000 || action.Action != "retry" && string.IsNullOrWhiteSpace(action.Reason))
            throw new ApiException(ApiErrors.InvalidRequest);

        await using var transaction = await database.Database.BeginTransactionAsync(token);
        await AuthorizeAsync(token);

        var actor = session.Id.ToString();
        var reason = action.Reason ?? "Повтор задания";
        var changed = action.Action switch
        {
            "retry" when action.TrackId is { } id => await RetryAsync(id, actor, token),
            "rollback" when action.Id is { } id => await decisions.RollbackAsync(id, actor, reason, token),
            "suspend" when action.Algorithm != null => await control.SuspendAsync(action.Algorithm, actor, reason, token),
            "mode" when action is { Algorithm: not null, Scenario: not null, Mode: not null } =>
                await control.SetAsync(new RecognitionMode(action.Algorithm, action.Scenario, action.Mode,
                    action.Allowed ?? []), actor, reason, token),
            _ => throw new ApiException(ApiErrors.InvalidRequest)
        };

        if (!changed)
            throw new ApiException(ApiErrors.RecognitionConflict);

        await transaction.CommitAsync(token);
    }

    private async Task<bool> RetryAsync(string id, string actor, CancellationToken token)
    {
        if (await queue.RevisionAsync(id, DateTimeOffset.MaxValue, token) is not { } revision)
            return false;

        await control.LogAsync(actor, "retry", RecognitionSettings.Algorithm, "*", id, token);
        return await queue.ScheduleAsync(revision, id, token);
    }

    private async Task AuthorizeAsync(CancellationToken token)
    {
        if (!await reviews.LockAsync(session.Id, administrator.GrantId, token))
            throw new ApiException(ApiErrors.AdministratorRequired);
    }
}
