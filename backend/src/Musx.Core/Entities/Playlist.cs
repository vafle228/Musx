namespace Musx.Core.Entities;

public sealed class Playlist
{
    public const int NameLimit = 80;

    public Guid UserId { get; init; }
    public Guid Id { get; init; }
    public string? ImportedFrom { get; set; }
    public long Sequence { get; private set; }
    public required string Name { get; set; }
}
