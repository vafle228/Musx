namespace Musx.Infrastructure.Persistence.Catalog;

public sealed record DecisionResult(Guid? Id, string Status, int GroupSize);
