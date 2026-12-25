namespace Musx.Infrastructure.Persistence.Catalog;

public sealed record PairDecision(
    string Left, string Right, string Decision, DateTimeOffset Date, string Reason, string Source, bool Correct = false);
