using Musx.Core.Playback;
using Musx.Infrastructure.Providers.Models;

namespace Musx.Api.Models;

internal record MediaTicket(
    PlaybackOwner Owner,
    string Id,
    string Ticket,
    string Url,
    PreparationState State,
    PreparedAudio Prepared,
    Guid? ConnectionId,
    CancellationToken Disconnected);
