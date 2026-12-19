namespace Musx.Core.Entities;

public sealed class SavedPlayback
{
    public Guid UserId { get; init; }
    public required string Snapshot { get; set; }
    public string? TrackId { get; set; }
    public string? PreparationId { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public long PositionMs { get; set; }
}
