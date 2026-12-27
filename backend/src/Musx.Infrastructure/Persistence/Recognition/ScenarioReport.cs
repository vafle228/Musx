using Musx.Core.Evaluation;

namespace Musx.Infrastructure.Persistence.Recognition;

public sealed record ScenarioReport(string Algorithm, string Scenario, string Mode, string[] Allowed,
    DecisionQuality[] Quality, double? Recall, double? Coverage, long Conflicts, long Insufficient);
