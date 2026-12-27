using Musx.Infrastructure.Persistence.Recognition;

namespace Musx.Api.Models.Responses;

public sealed record RecognitionDashboard(long Publications, long Recordings, long Copies,
    bool WorkerOnline, bool Paused, long Queued, long Processed, long Failed, long Lost, int PerMinute,
    double Coverage, AnalysisError[] Jobs, ScenarioReport[] Versions, RecordingHistory[] History);
