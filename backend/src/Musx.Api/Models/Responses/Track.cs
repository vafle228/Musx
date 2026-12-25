using System.Text.Json.Serialization;
using Musx.Core.Playback;
using Musx.Infrastructure.Providers.Models;

namespace Musx.Api.Models.Responses;

public sealed record Track(
    string TrackId,
    string Title,
    string Artist,
    string DefaultSourceId,
    Source[] Sources,
    string Kind = TrackKinds.Uncertain,
    bool Liked = false,
    string? CoverUrl = null)
{
    [JsonIgnore]
    internal PublicationDetails? Details { get; init; }

    [JsonIgnore]
    internal string? Availability { get; init; }
}
