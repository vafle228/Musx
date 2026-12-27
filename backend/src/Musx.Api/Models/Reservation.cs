using Musx.Api.Models.Responses;

namespace Musx.Api.Models;

internal sealed record Reservation : MediaTicket
{
    public Reservation(MediaTicket ticket, Preparation preparation) : base(ticket)
    {
        Preparation = preparation;
    }

    public Preparation Preparation { get; }
    public DateTimeOffset ObservedAt { get; init; }
    public PlaybackSession? Next { get; init; }
    public PreloadedEntry? Preload { get; init; }
    public Track? Replacement { get; init; }
    public TaskCompletionSource<bool> Activation { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}
