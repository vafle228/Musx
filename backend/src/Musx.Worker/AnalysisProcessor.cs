using Musx.Core.Recognition;
using Musx.Infrastructure.Persistence.Recognition;
using Musx.Infrastructure.Recognition;
using Musx.Worker.Exceptions;

namespace Musx.Worker;

public sealed class AnalysisProcessor
{
    private const int BatchSize = 16;
    private readonly FingerprintStore fingerprints;
    private readonly PredictionWriter predictions;
    private readonly AudioAnalyzer analyzer;

    public AnalysisProcessor(FingerprintStore fingerprints, PredictionWriter predictions, AudioAnalyzer analyzer)
    {
        this.fingerprints = fingerprints;
        this.predictions = predictions;
        this.analyzer = analyzer;
    }

    public async Task<bool> RunAsync(AnalysisJob job, IncomingAudio? audio, CancellationToken token)
    {
        var card = await fingerprints.CardAsync(job.Revision, token);
        if (card == null || !await predictions.EnabledAsync(card, token))
            return false;

        if (audio != null && !card.ContentChanged)
        {
            var fragment = await analyzer.AnalyzeAsync(audio.Data, audio.Format, audio.StartMs, token);
            if (fragment.StartMs >= card.Duration)
                throw new InvalidDataException(WorkerErrorMessages.OutsidePublication);

            if (!await fingerprints.SaveAsync(job, fragment, token))
                return false;
        }

        var profile = await fingerprints.ProfileAsync(card, token);
        var keys = profile?.Fragments.SelectMany(fragment => fragment.Keys).Distinct().ToArray() ?? [];
        var cursor = audio == null || card.ContentChanged ? await predictions.CursorAsync(job, token) : null;
        var candidates = await fingerprints.CandidatesAsync(card, keys, cursor, BatchSize + 1, token);

        foreach (var candidate in candidates.Take(BatchSize))
        {
            if (await fingerprints.CardAsync(candidate.Revision, token) is not { } other)
                continue;

            var first = string.CompareOrdinal(card.TrackId, other.TrackId) < 0;
            var left = first ? card : other;
            var right = first ? other : card;
            if (!await predictions.EnabledAsync(Prediction.ScenarioFor(left, right), token))
                continue;

            var match = await CompareAsync(left, right, first, profile, candidate, token);
            if (match.Candidate || candidate.PreviouslyMatched)
                await predictions.SaveAsync(job, Prediction.Create(left, right, match), token, other);
        }

        var more = candidates.Length > BatchSize;
        await predictions.CheckpointAsync(job, more ? candidates[BatchSize - 1].Revision : null, token);

        return more;
    }

    private async Task<RecordingMatch> CompareAsync(AnalysisCard left, AnalysisCard right, bool first,
        RecordingProfile? profile, MatchCandidate candidate, CancellationToken token)
    {
        if (left.ContentChanged || right.ContentChanged)
            return new RecordingMatch(RecognitionOutcome.Conflict, 0, "incompatible-fragments", candidate.Direct);

        if (profile != null && await fingerprints.ProfileAsync(first ? right : left, token) is { } target)
            return RecordingMatcher.Compare(first ? profile : target, first ? target : profile, token, candidate.Direct);

        // При нехватке памяти сохраняем отбор по карточкам. Нельзя считать прямую связь
        // подтверждением копии, пока не проверены уже имеющиеся отпечатки.
        var metadata = RecordingMatcher.Compare(left.Profile([]), right.Profile([]), token, candidate.Direct);
        return metadata.Outcome == RecognitionOutcome.Conflict
            ? metadata
            : new RecordingMatch(RecognitionOutcome.Insufficient, 0, "duration-limit", metadata.Candidate);
    }
}
