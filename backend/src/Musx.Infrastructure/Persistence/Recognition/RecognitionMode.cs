namespace Musx.Infrastructure.Persistence.Recognition;

public sealed record RecognitionMode(string Algorithm, string Scenario, string Mode, string[] Allowed);
