using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Musx.Api.Models.Requests;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PlaySample(
    [property: JsonRequired] [Range(0, int.MaxValue)] int Sample,
    [Required] string TrackId,
    [Required] string SourceId,
    [property: JsonRequired] DateTimeOffset StartedAt,
    [property: JsonRequired] long PositionMs,
    [property: JsonRequired] long ListenedMs,
    [StringLength(32)] string? PreparationId = null,
    bool Ended = false,
    [MaxLength(1000)] string[]? LikedTrackIds = null,
    long[]? PlayedRangesMs = null,
    long? MediaDurationMs = null,
    bool Offline = false,
    OfflineEntry? OfflineEntry = null);
