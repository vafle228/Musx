using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Musx.Api.Models.Requests;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SettingsPatch(
    [Required] RecommendationSettings Recommendations,
    [MaxLength(1000)] string[]? LikedTrackIds = null);
