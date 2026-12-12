using System.Text.Json.Serialization;

namespace Musx.Api.Models.Requests;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record Target(
    string Type,
    string? TrackId = null,
    string? MoodId = null,
    string? EntryId = null,
    string? ListId = null);
