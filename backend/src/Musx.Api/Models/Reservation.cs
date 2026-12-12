using Musx.Api.Models.Responses;
using Musx.Core.Playback;
using Musx.Infrastructure.Providers.Models;

namespace Musx.Api.Models;

internal sealed record Reservation(
    PlaybackOwner Owner,
    string Ticket,
    Preparation Preparation,
    PreparationState State,
    PreparedAudio Audio,
    PlaybackSession? Next = null,
    PreloadedEntry? Preload = null,
    Guid? ConnectionId = null,
    CancellationToken Disconnected = default)
{
    public TaskCompletionSource<bool> Activation { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}
