using Musx.RecordingPilot.Analysis;

namespace Musx.RecordingPilot;

internal sealed record Result(Example Pair, Card A, Card B, Evidence Scores, long AnalyzedMsA, long AnalyzedMsB);
