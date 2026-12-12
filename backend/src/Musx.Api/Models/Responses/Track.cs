using Musx.Core.Playback;

namespace Musx.Api.Models.Responses;

public sealed record Track(
    string TrackId,
    string Title,
    string Artist,
    string DefaultSourceId,
    Source[] Sources,
    string Kind = TrackKinds.Uncertain,
    bool Liked = false,
    string? CoverUrl = null);
