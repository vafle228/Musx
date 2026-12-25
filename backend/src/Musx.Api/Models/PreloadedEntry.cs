namespace Musx.Api.Models;

internal sealed record PreloadedEntry(string EntryId, string TrackId, string SourceId, string[]? LikedTrackIds);
