namespace Musx.Infrastructure.Persistence.Recognition;

public sealed record AnalysisJob(
    Guid Revision, string TrackId, Guid Lease, long Generation, int Attempts);
