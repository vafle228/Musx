using System.ComponentModel.DataAnnotations;

namespace Musx.Api.Models.Requests;

public sealed record PrepareRequest(
    Target Target,
    string? SourceId = null,
    [MaxLength(1000)] string[]? LikedTrackIds = null,
    string? SkippedEntryId = null,
    bool Preload = false,
    [Range(1, int.MaxValue)] int? AdvanceCount = null,
    [RegularExpression("youtube|yandex")] string? PreferredProvider = null);
