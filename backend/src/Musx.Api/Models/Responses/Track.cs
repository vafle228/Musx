namespace Musx.Api.Models.Responses;

public sealed record Track(
    string TrackId,
    string Title,
    string Artist,
    string DefaultSourceId,
    Source[] Sources,
    string Kind = "uncertain",
    bool Liked = false);
