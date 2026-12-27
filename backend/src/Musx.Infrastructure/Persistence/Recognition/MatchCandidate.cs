namespace Musx.Infrastructure.Persistence.Recognition;

public sealed record MatchCandidate(Guid Revision, bool Direct, bool PreviouslyMatched);
