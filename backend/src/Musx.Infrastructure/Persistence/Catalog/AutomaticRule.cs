namespace Musx.Infrastructure.Persistence.Catalog;

internal sealed record AutomaticRule(Guid Id, string Left, string Right, string Decision, string Status, bool Blocked)
{
    public bool Enabled => Status is "applied" or "conflict";
}
