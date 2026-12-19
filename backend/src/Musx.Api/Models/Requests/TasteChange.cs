using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Musx.Api.Models.Requests;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class TasteChange
{
    [Range(0, long.MaxValue)]
    public required long Revision { get; init; }

    [Required, RegularExpression("toggle|rate|examples|cards|answer|undo_transfer|undo|finish|skip|reset")]
    public required string Action { get; init; }

    [RegularExpression("track|artist")]
    public string? Kind { get; init; }

    public string? TrackId { get; init; }

    [RegularExpression("like|less_similar|unknown")]
    public string? Answer { get; init; }
}
