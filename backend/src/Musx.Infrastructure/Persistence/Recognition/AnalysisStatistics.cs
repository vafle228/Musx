namespace Musx.Infrastructure.Persistence.Recognition;

public sealed record AnalysisStatistics(long Publications, long Recordings, long Copies, bool WorkerOnline,
    bool Paused, long Queued, long Processed, long Failed, long Lost, int PerMinute, double Coverage);
