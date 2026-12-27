namespace Musx.Infrastructure.Persistence.Recognition;

public sealed record ScenarioTotals(string Algorithm, string Scenario, string Mode, string[] Allowed,
    double? Recall, double? Coverage, long Conflicts, long Insufficient);
