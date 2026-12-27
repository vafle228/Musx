namespace Musx.Core.Recognition;

public static class RecordingMatcher
{
    private const int MaxDurationMs = 24 * 60 * 60 * 1000;
    private const double CandidateThreshold = 0.75;
    private const double CopyThreshold = 0.90;

    public static RecordingMatch Compare(RecordingProfile left, RecordingProfile right,
        CancellationToken cancellationToken = default, bool directLink = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var a = new RecordingCard(left);
        var b = new RecordingCard(right);
        var selected = directLink || a.IsCandidate(b);
        if (directLink && (!a.SameDuration(b) || !a.SameVersion(b)))
            return new(RecognitionOutcome.Conflict, 0, "direct-link-conflict", true);

        if (left.Fragments.Count == 0 || right.Fragments.Count == 0)
            return directLink
                ? new(RecognitionOutcome.Copy, 1, "verified-version-link", true)
                : new(RecognitionOutcome.Insufficient, 0, "missing-audio", selected);

        if (left.Fragments.Any(f => f.EndMs > MaxDurationMs) || right.Fragments.Any(f => f.EndMs > MaxDurationMs))
            return new(RecognitionOutcome.Insufficient, 0, "duration-limit", selected);

        var first = new RecordingTimeline(left, cancellationToken);
        var second = new RecordingTimeline(right, cancellationToken);
        if (first.Conflict || second.Conflict)
            return new(RecognitionOutcome.Conflict, 0, "incompatible-fragments", true);

        var (score, seconds) = first.Align(second, cancellationToken);
        selected |= score >= CandidateThreshold;
        var complete = left.DurationMs > 0 && left.CoveredMs == left.DurationMs
            && right.DurationMs > 0 && right.CoveredMs == right.DurationMs;
        if (!complete || score == 0)
        {
            if (score > 0 && score < CandidateThreshold && directLink)
                return new(RecognitionOutcome.Conflict, score, "direct-link-conflict", true);
            if (score >= CopyThreshold && (!a.SameVersion(b) || first.Contradicts(second, seconds, cancellationToken)))
                return new(RecognitionOutcome.Conflict, score, "partial-conflict", true);

            return new(RecognitionOutcome.Insufficient, score, "incomplete-coverage", selected);
        }

        var ratio = (double)left.DurationMs / right.DurationMs;
        if (ratio is >= 0.7 and < 0.97 or > 1.03 and <= 1.43)
        {
            var tempo = ProcessingEvidence.TempoSimilarity(first.Frames, second.Frames, ratio, cancellationToken);
            if (tempo >= 0.96)
            {
                if (directLink)
                    return new(RecognitionOutcome.Conflict, tempo, "direct-link-conflict", true);
                if ((ratio > 1 ? a.Slowed : a.Faster) && b.CanBeSourceOf(a) && !b.Slowed && !b.Faster)
                    return new(RecognitionOutcome.DerivedLeft, tempo, "tempo-and-version", true);
                if ((ratio < 1 ? b.Slowed : b.Faster) && a.CanBeSourceOf(b) && !a.Slowed && !a.Faster)
                    return new(RecognitionOutcome.DerivedRight, tempo, "tempo-and-version", true);

                return new(RecognitionOutcome.Different, tempo, "tempo", true);
            }
        }

        if (a.Mashup != b.Mashup && a.SameDuration(b))
        {
            var similarity = ProcessingEvidence.LayerSimilarity(first.Frames, second.Frames, cancellationToken);
            if (similarity is >= 0.25 and < 0.98 && !directLink)
                return new(a.Mashup ? RecognitionOutcome.DerivedLeft : RecognitionOutcome.DerivedRight,
                    similarity, "shared-layer", true);
        }

        if (score < CandidateThreshold)
            return directLink
                ? new(RecognitionOutcome.Conflict, score, "direct-link-conflict", true)
                : new(RecognitionOutcome.Unknown, score, "no-alignment", selected);

        var spectrum = SpectralComparison.Compare(first.Frames, second.Frames, seconds, cancellationToken);
        if (score >= CopyThreshold && a.SameVersion(b) && VerifiedCopy(spectrum))
            return new(RecognitionOutcome.Copy, score, "chromaprint-stereo-spectrum-envelope", true);

        if (directLink)
            return new(RecognitionOutcome.Conflict, score, "direct-link-conflict", true);

        if (score >= CopyThreshold && spectrum is { StereoDistance: > 0.1, SpectralDistance: <= 0.05,
            EnvelopeDistance: <= 0.1, OverlapSimilarity: >= 0.95 })
        {
            if (a.Spatial && !b.Spatial && b.CanBeSourceOf(a))
                return new(RecognitionOutcome.DerivedLeft, score, "stereo-and-version", true);
            if (b.Spatial && !a.Spatial && a.CanBeSourceOf(b))
                return new(RecognitionOutcome.DerivedRight, score, "stereo-and-version", true);

            return new(RecognitionOutcome.Different, score, "stereo", true);
        }

        return new(RecognitionOutcome.Conflict, score, Difference(a, b, spectrum), true);
    }

    private static bool VerifiedCopy(SpectralComparison spectrum) => spectrum is
    {
        CoverageA: >= 0.90, CoverageB: >= 0.90, OverlapSimilarity: >= 0.95,
        SpectralDistance: <= 0.03, StereoDistance: <= 0.04, EnvelopeDistance: <= 0.03,
        LongestDifferenceMs: < 500
    };

    private static string Difference(RecordingCard a, RecordingCard b, SpectralComparison spectrum)
    {
        if (!a.SameVersion(b))
            return "version-tag";
        if (spectrum.LongestDifferenceMs >= 500)
            return "changed-passage";
        if (spectrum.StereoDistance > 0.04)
            return "stereo";
        if (spectrum.EnvelopeDistance > 0.03)
            return "envelope";

        return "spectrum";
    }
}
