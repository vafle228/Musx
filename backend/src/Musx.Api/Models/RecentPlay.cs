using Musx.Api.Models.Responses;
using Musx.Core.Playback;

namespace Musx.Api.Models;

internal sealed record RecentPlay(
    string PreparationId,
    string EntryId,
    string TrackId,
    bool Explicit,
    string? Category,
    bool Skipped = false,
    DateTimeOffset? ActivatedAt = null,
    Recording? CatalogRecording = null,
    Track? PendingTrack = null,
    DateTimeOffset? MediaExpiresAt = null);
