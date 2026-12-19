namespace Musx.Api.Models;

internal sealed record ImportedPlaylist(Guid Id, HashSet<string> TrackIds);
