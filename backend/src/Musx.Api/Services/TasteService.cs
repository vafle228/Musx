using Microsoft.EntityFrameworkCore;
using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Core.Entities;
using Musx.Infrastructure.Persistence;
using Npgsql;

namespace Musx.Api.Services;

public sealed class TasteService
{
    private const int MaxExamples = 2;
    private readonly AppDbContext database;
    private readonly TasteCatalog catalog;

    public TasteService(AppDbContext database, TasteCatalog catalog)
    {
        this.database = database;
        this.catalog = catalog;
    }

    public async Task<TasteState> GetAsync(Guid userId, CancellationToken cancellationToken)
    {
        var row = await database.TastePreferences.FindAsync([userId], cancellationToken);

        return VisibleState(TasteFactory.Create(row ?? new TastePreference { UserId = userId }));
    }

    public async Task<TasteState> ChangeAsync(Guid userId, TasteChange change, CancellationToken cancellationToken)
    {
        var row = await database.TastePreferences.FindAsync([userId], cancellationToken);
        if ((row?.Revision ?? 0) != change.Revision)
            throw new ApiException(ApiErrors.TasteChanged);

        row ??= database.TastePreferences.Add(new TastePreference { UserId = userId }).Entity;
        var state = TasteFactory.Create(row);
        var updated = await ApplyAsync(userId, state, change, cancellationToken);
        updated = updated with { Revision = state.Revision + 1 };
        TasteFactory.Update(row, updated);

        // Запрос карточки выполняем без блокировки. Одна запись с проверкой Revision атомарно
        // заменяет черновик и подтверждённые ответы. Два первых выбора конкурируют за ключ аккаунта.
        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            throw new ApiException(ApiErrors.TasteChanged, exception);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new ApiException(ApiErrors.TasteChanged, exception);
        }

        return VisibleState(updated);
    }

    private async Task<TasteState> ApplyAsync(
        Guid userId, TasteState state, TasteChange change, CancellationToken cancellationToken)
    {
        if (change.Action != "toggle" && (change.TrackId is not null || change.Kind is not null)
            || change.Action != "answer" && change.Answer is not null)
            throw new ApiException(ApiErrors.InvalidRequest);

        var draft = state.Draft ?? state.Confirmed ?? new TasteSelection("examples", [], null, []);
        switch (change.Action)
        {
            case "skip":
                return state with { Status = state.Confirmed is null ? "skipped" : "completed", Draft = null };
            case "reset":
                return state with { Status = "skipped", Confirmed = null, Draft = null };
            case "toggle" when draft.Step == "examples" && change.Kind is "track" or "artist"
                && TrackFactory.IsValidId(change.TrackId):
                draft = Toggle(userId, draft, change.Kind, change.TrackId!);
                break;
            case "examples":
                draft = draft with { Step = "examples", Current = null };
                break;
            case "cards" when draft.Examples.Length > 0:
                draft = draft with { Step = "cards" };
                break;
            case "answer" when draft.Current is not null && change.Answer is "like" or "less_similar" or "unknown":
                var answer = new TasteAnswer(draft.Current, change.Answer);
                draft = draft with { Current = null, Answers = [.. draft.Answers, answer] };
                break;
            case "undo" when draft.Step == "cards" && VisibleDraft(draft).Answers.LastOrDefault() is { } last:
                draft = draft with { Current = last.Track, Answers = draft.Answers.Except([last]).ToArray() };
                break;
            case "finish" when draft.Examples.Length > 0:
                var answers = VisibleDraft(draft).Answers.Where(item => item.Answer != "unknown").ToArray();
                var confirmed = new TasteSelection("examples", draft.Examples, null, answers);
                return state with { Status = "completed", Confirmed = confirmed, Draft = null };
            default:
                throw new ApiException(ApiErrors.InvalidRequest);
        }

        if (draft.Step == "cards" && draft.Current is null)
            draft = draft with { Current = await catalog.NextAsync(userId, VisibleDraft(draft), cancellationToken) };

        return state with { Draft = draft };
    }

    private static TasteState VisibleState(TasteState state) =>
        state.Draft is null ? state : state with { Draft = VisibleDraft(state.Draft) };

    private static TasteSelection VisibleDraft(TasteSelection draft)
    {
        // До «Готово» лишь скрываем ответы на выбранные треки. Снятие примера возвращает ответ на своё место.
        var songs = draft.Examples.Where(item => item.Kind == "track")
            .Select(item => TrackFactory.Candidate(item.Track)).ToArray();
        if (songs.Length == 0 || draft.Answers.Length == 0)
            return draft;

        var answers = draft.Answers.Where(item => !songs.Any(TrackFactory.Candidate(item.Track).SameRecording));

        return draft with { Answers = answers.ToArray() };
    }

    private TasteSelection Toggle(Guid userId, TasteSelection draft, string kind, string trackId)
    {
        var examples = draft.Examples;
        var saved = examples.FirstOrDefault(item => item.Kind == kind && item.Track.TrackId == trackId);
        if (saved is not null)
            return draft with { Examples = examples.Except([saved]).ToArray() };

        if (examples.Length >= MaxExamples)
            throw new ApiException(ApiErrors.InvalidRequest);

        var track = catalog.GetExample(userId, trackId);
        var candidate = TrackFactory.Candidate(track);
        if (kind == "artist")
        {
            if (examples.Any(item => item.Kind == "artist" && string.Equals(
                TrackFactory.Candidate(item.Track).ArtistKey, candidate.ArtistKey, StringComparison.OrdinalIgnoreCase)))
                throw new ApiException(ApiErrors.InvalidRequest);
        }
        else if (examples.Any(item => item.Kind == "track" && candidate.SameRecording(TrackFactory.Candidate(item.Track))))
            throw new ApiException(ApiErrors.InvalidRequest);

        return draft with { Examples = [.. examples, new TasteExample(kind, track)] };
    }
}
