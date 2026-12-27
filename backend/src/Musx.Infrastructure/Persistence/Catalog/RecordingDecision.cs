namespace Musx.Infrastructure.Persistence.Catalog;

public sealed record RecordingDecision(
    string Left, Guid LeftRevision, string Right, Guid RightRevision, string Kind,
    string? Algorithm, string Scenario, string Actor, string Reason)
{
    public bool Relation => Kind is "derivedA" or "derivedB" or "work";

    // Идентичность пары не зависит от порядка карточек. derivedA означает обработку справа налево.
    public RecordingDecision Ordered() => string.CompareOrdinal(Left, Right) < 0 ? this : this with
    {
        Left = Right,
        Right = Left,
        LeftRevision = RightRevision,
        RightRevision = LeftRevision,
        Kind = Kind switch { "derivedA" => "derivedB", "derivedB" => "derivedA", _ => Kind }
    };
}
