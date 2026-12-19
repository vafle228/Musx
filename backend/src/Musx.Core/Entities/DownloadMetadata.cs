namespace Musx.Core.Entities;

public sealed class DownloadMetadata
{
    public Guid UserId { get; init; }
    public required string TrackId { get; init; }
    public required string Track { get; init; }
}
