using Musx.Core.Recognition;
using Musx.Core.Catalog;
using Musx.Infrastructure.Persistence.Catalog;

namespace Musx.Infrastructure.Persistence.Recognition;

public sealed record Prediction(
    Guid Id, string First, Guid A, string Second, Guid B, string Algorithm, string Scenario,
    string Outcome, double Confidence, string Reason)
{
    public static Prediction Create(AnalysisCard left, AnalysisCard right, RecordingMatch match)
    {
        var outcome = match.Outcome switch
        {
            RecognitionOutcome.Copy => "same",
            RecognitionOutcome.Different => "different",
            RecognitionOutcome.DerivedLeft => "derivedA",
            RecognitionOutcome.DerivedRight => "derivedB",
            RecognitionOutcome.Conflict => "conflict",
            RecognitionOutcome.Insufficient => "insufficient",
            _ => "unknown"
        };

        return new Prediction(Guid.NewGuid(), left.TrackId, left.Revision, right.TrackId, right.Revision,
            RecognitionSettings.Algorithm, ScenarioFor(left, right), outcome, match.Confidence, match.Reason);
    }

    public static string ScenarioFor(AnalysisCard left, AnalysisCard right)
    {
        var yandex = left.TrackId.StartsWith("ym:", StringComparison.Ordinal);
        var cross = yandex != right.TrackId.StartsWith("ym:", StringComparison.Ordinal);
        var platform = cross ? "cross" : yandex ? "yandex" : "youtube";
        var kind = left.Kind == "mix" || right.Kind == "mix" ? "mix" : Treatment(left, right);

        return $"{kind}/{platform}";
    }

    private static string Treatment(AnalysisCard left, AnalysisCard right)
    {
        var first = RecordingVersion.Markers(left.Title + " " + left.Version);
        var second = RecordingVersion.Markers(right.Title + " " + right.Version);

        return first.Union(second).ToArray() switch
        {
            [] => string.IsNullOrWhiteSpace(left.Version) && string.IsNullOrWhiteSpace(right.Version) ? "music" : "version",
            [var kind] => kind,
            _ => "combined"
        };
    }

    public RecordingDecision Decision(string kind, string actor, bool manual = false, string? reason = null) =>
        new(First, A, Second, B, kind, manual ? null : Algorithm, Scenario, actor, reason ?? Reason);
}
