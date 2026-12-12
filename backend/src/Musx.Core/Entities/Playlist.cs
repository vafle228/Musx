namespace Musx.Core.Entities;

public sealed class Playlist
{
    public Guid UserId { get; init; }
    public Guid Id { get; init; }
    public long Sequence { get; private set; }
    public required string Name { get; set; }
}
