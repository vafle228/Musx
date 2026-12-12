using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Musx.Api.Models.Requests;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ProfileChange
{
    [Required, MaxLength(100)]
    public required string Name { get; init; }

    [MaxLength(64_000)]
    public required string? Avatar { get; init; }
}
