using Microsoft.EntityFrameworkCore;
using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Api.Models;
using Musx.Api.Models.Requests;
using Musx.Api.Models.Responses;
using Musx.Infrastructure.Persistence;
using Npgsql;
using TastePreference = Musx.Core.Entities.TastePreference;

namespace Musx.Api.Services;

public sealed class TasteService
{
    private const string Like = "like";
    private const string LessSimilar = "less_similar";
    private const string Unknown = "unknown";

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

    internal async Task<Track> GetTrackAsync(Guid userId, string trackId, CancellationToken cancellationToken) =>
        GetTrack(userId, await GetAsync(userId, cancellationToken), trackId);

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
        if (change.Action is not ("toggle" or "rate") && (change.TrackId is not null || change.Kind is not null)
            || change.Action is not ("answer" or "rate") && change.Answer is not null)
            throw new ApiException(ApiErrors.InvalidRequest);

        var draft = state.Draft as TasteDraft
            ?? new TasteDraft("examples", state.Confirmed?.Examples ?? [], null, state.Confirmed?.Answers ?? []);
        var transfer = draft.LastTransfer;
        draft = draft with { LastTransfer = null };
        switch (change.Action)
        {
            case "skip":
                return state with { Status = state.Confirmed is null ? "skipped" : "completed", Draft = null };
            case "reset":
                return state with { Status = "skipped", Confirmed = null, Draft = null };
            case "toggle" or "rate" when draft.Step == "examples":
                if (change.Kind is not ("track" or "artist") || !TrackFactory.IsValidId(change.TrackId))
                    throw new ApiException(ApiErrors.InvalidRequest);
                if (change.Action == "rate" && !ValidRating(change.Kind, change.Answer))
                    throw new ApiException(ApiErrors.InvalidRequest);

                var track = GetTrack(userId, state, change.TrackId!);
                draft = change.Action == "toggle"
                    ? Toggle(draft, change.Kind, track)
                    : Rate(draft, change.Kind, track, change.Answer!);
                break;
            case "undo_transfer" when draft.Step == "examples" && transfer is not null:
                draft = UndoTransfer(draft, transfer);
                break;
            case "examples":
                draft = draft with { Step = "examples", Current = null, UndoCount = 0 };
                break;
            case "cards":
                draft = draft with { Step = "cards" };
                break;
            case "answer" when draft.Current is not null && change.Answer is Like or LessSimilar or Unknown:
                var answer = new TasteAnswer(draft.Current, change.Answer);
                draft = draft with
                {
                    Current = null,
                    Answers = [.. draft.Answers, answer],
                    UndoCount = draft.UndoCount + 1
                };
                break;
            case "undo" when draft.Step == "cards" && draft.UndoCount > 0:
                draft = draft with
                {
                    Current = draft.Answers[^1].Track,
                    Answers = draft.Answers[..^1],
                    UndoCount = draft.UndoCount - 1
                };
                break;
            case "finish":
                var answers = VisibleDraft(draft).Answers.Where(item => item.Answer != Unknown).ToArray();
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
        if (draft.Examples.Length == 0 || draft.Answers.Length == 0)
            return draft;

        // До сохранения лишь скрываем ответы на выбранные треки. Снятие примера возвращает ответ на своё место.
        var songs = draft.Examples.Where(item => item.Kind == "track")
            .Select(item => TrackFactory.Candidate(item.Track)).ToArray();
        var answers = draft.Answers.Where(item => !songs.Any(TrackFactory.Candidate(item.Track).SameRecording));

        return draft with { Answers = answers.ToArray() };
    }

    private Track GetTrack(Guid userId, TasteState state, string trackId) =>
        FindTrack(state.Draft, trackId) ?? FindTrack(state.Confirmed, trackId) ?? catalog.GetExample(userId, trackId);

    private static Track? FindTrack(TasteSelection? selection, string trackId)
    {
        if (selection is null || selection.Current?.TrackId == trackId)
            return selection?.Current;

        return selection.Examples.FirstOrDefault(item => item.Track.TrackId == trackId)?.Track
            ?? selection.Answers.FirstOrDefault(item => item.Track.TrackId == trackId)?.Track;
    }

    private static bool ValidRating(string kind, string? answer) =>
        answer is Like or Unknown || kind == "track" && answer == LessSimilar;

    private static int ExampleIndex(TasteSelection draft, string kind, Track track)
    {
        var candidate = TrackFactory.Candidate(track);
        return Array.FindIndex(draft.Examples, item => item.Kind == kind && (kind == "artist"
            ? candidate.ArtistKey.Equals(TrackFactory.Candidate(item.Track).ArtistKey, StringComparison.OrdinalIgnoreCase)
            : candidate.SameRecording(TrackFactory.Candidate(item.Track))));
    }

    private static TasteDraft Toggle(TasteDraft draft, string kind, Track track)
    {
        var index = ExampleIndex(draft, kind, track);
        if (index < 0)
            return draft with { Examples = [.. draft.Examples, new TasteExample(kind, track)] };
        if (draft.Examples[index].Track.TrackId != track.TrackId)
            throw new ApiException(ApiErrors.InvalidRequest);

        return draft with { Examples = [.. draft.Examples[..index], .. draft.Examples[(index + 1)..]] };
    }

    private static TasteDraft Rate(TasteDraft draft, string kind, Track track, string answer)
    {
        var index = ExampleIndex(draft, kind, track);
        if (kind == "track")
        {
            var candidate = TrackFactory.Candidate(track);
            var previous = Array.FindIndex(draft.Answers, item => candidate.SameRecording(TrackFactory.Candidate(item.Track)));
            if (index >= 0 && answer == LessSimilar)
                draft = draft with { LastTransfer = new TasteTransfer(draft.Examples[index].Track, index, null) };

            if (previous >= 0)
            {
                var old = draft.Answers[previous];
                if (index < 0 && old.Answer == answer)
                    return draft;
                if (index < 0 && old.Answer != Unknown && answer != Unknown)
                    draft = draft with { LastTransfer = new TasteTransfer(old.Track, previous, old.Answer) };

                draft = draft with { Answers = [.. draft.Answers[..previous], .. draft.Answers[(previous + 1)..]] };
            }

            if (answer == LessSimilar)
                draft = draft with { Answers = [.. draft.Answers, new TasteAnswer(track, answer)] };
        }

        if (index >= 0 && answer != Like)
            return draft with { Examples = [.. draft.Examples[..index], .. draft.Examples[(index + 1)..]] };
        if (index < 0 && answer == Like)
            return draft with { Examples = [.. draft.Examples, new TasteExample(kind, track)] };

        return draft;
    }

    private static TasteDraft UndoTransfer(TasteDraft draft, TasteTransfer transfer)
    {
        // Порядок примеров определяет старт волны, порядок ответов — следующую карточку.
        var restored = Rate(draft, "track", transfer.Track, Unknown);
        var index = transfer.Index;
        if (transfer.CardAnswer is null)
        {
            var examples = restored.Examples;
            var example = new TasteExample("track", transfer.Track);
            return restored with { Examples = [.. examples[..index], example, .. examples[index..]] };
        }

        var answers = restored.Answers;
        var answer = new TasteAnswer(transfer.Track, transfer.CardAnswer);
        return restored with { Answers = [.. answers[..index], answer, .. answers[index..]] };
    }
}
