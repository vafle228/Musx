namespace Musx.Core.Recognition;

// DerivedLeft означает, что левая запись создана на основе правой.
public sealed record RecordingMatch(RecognitionOutcome Outcome, double Confidence, string Reason, bool Candidate);
