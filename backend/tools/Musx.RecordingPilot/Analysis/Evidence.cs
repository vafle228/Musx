using Musx.Core.Recognition;

namespace Musx.RecordingPilot.Analysis;

internal sealed record Evidence(bool Baseline, bool Metadata, FingerprintMatch? Fingerprint, SpectralComparison? Spectrum,
    FingerprintMatch? Extended = null)
{
    // Исследовательские пороги на обучающих примерах. Совпадение карточек только расширяет отбор.
    private const double SelectionThreshold = 0.75;
    private const double CopyThreshold = 0.90;
    public bool FingerprintCandidate => Fingerprint?.Similarity >= SelectionThreshold;
    public bool Candidate => Metadata || FingerprintCandidate || Extended?.Similarity >= SelectionThreshold;
    public bool FingerprintCopy => Fingerprint?.Similarity >= CopyThreshold;
    private bool Similar => FingerprintCopy || Extended?.Similarity >= CopyThreshold;
    public bool VerifiedCopy => Similar && Spectrum is
    {
        CoverageA: >= 0.90, CoverageB: >= 0.90, SpectralDistance: <= 0.03, StereoDistance: <= 0.04,
        EnvelopeDistance: <= 0.03, OverlapSimilarity: >= 0.95
    };

    public string Outcome => (Candidate, Fingerprint, VerifiedCopy) switch
    {
        (false, _, _) => "not-selected",
        (_, null, _) => "insufficient",
        (_, _, true) => "copy",
        _ when Similar || Baseline => "conflict",
        _ => "undecided"
    };

    public static Evidence Compare(Card a, Card b, Profile left, Profile? right)
    {
        var baseline = a.Matches(b);
        var metadata = baseline || a.IsCandidate(b);
        if (right is null)
            return new Evidence(baseline, metadata, null, null);

        var match = FingerprintMatch.Compare(left.Fingerprint, right.Fingerprint);
        var extended = match?.Similarity < SelectionThreshold
            ? FingerprintMatch.FindLongIntro(left.Fingerprint, right.Fingerprint)
            : null;
        var best = extended ?? match;
        var spectrum = best is null ? null : left.Spectrum.Compare(right.Spectrum, best.OffsetSeconds);

        return new Evidence(baseline, metadata, match, spectrum, extended);
    }
}
