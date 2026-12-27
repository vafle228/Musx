namespace Musx.Infrastructure.Persistence.Recognition;

public sealed record RecordingHistory(Guid Id, DateTimeOffset At, string Actor, string Action,
    string? Algorithm, string Scenario, string Reason, bool Reversible);
