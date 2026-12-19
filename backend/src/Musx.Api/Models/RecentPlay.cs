namespace Musx.Api.Models;

internal sealed record RecentPlay(
    string PreparationId,
    string EntryId,
    string TrackId,
    bool Explicit,
    string? Category,
    bool Skipped = false);
