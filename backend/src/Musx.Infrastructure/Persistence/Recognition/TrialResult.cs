namespace Musx.Infrastructure.Persistence.Recognition;

internal sealed record TrialResult(string Algorithm, string Scenario, string Kind, int Planned, int Count, int Errors,
    int Unknown, bool Finished);
