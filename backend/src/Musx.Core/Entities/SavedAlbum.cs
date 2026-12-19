namespace Musx.Core.Entities;

public sealed class SavedAlbum
{
    public Guid UserId { get; init; }
    public required string AlbumKey { get; init; }
    public string? Metadata { get; set; }
    public long Sequence { get; private set; }
}
