namespace Musx.Core.Entities;

public sealed class WaveFeedback
{
    public Guid UserId { get; init; }
    public Guid FeedbackId { get; init; }
    public required string TrackId { get; init; }
    public required string Artist { get; init; }
}
