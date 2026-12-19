namespace Musx.Core.Entities;

public sealed class CollectionTrack
{
    public long Sequence { get; private set; }
    public Guid UserId { get; init; }
    public string? ImportedFrom { get; set; }
    // Без плейлиста запись относится к разделу «Мне нравится».
    public Guid? PlaylistId { get; init; }
    public required string TrackId { get; init; }
    public string? CoverUrl { get; init; }
    public required string Title { get; init; }
    public required string Artist { get; init; }
    public required string Kind { get; init; }
    public long DurationMs { get; init; }
}
