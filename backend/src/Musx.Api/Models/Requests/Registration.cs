using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Musx.Api.Models.Requests;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class Registration
{
    [Required, MaxLength(100)]
    public required string Name { get; init; }

    [Required, EmailAddress, MaxLength(254)]
    public required string Email { get; init; }

    [Required, StringLength(128, MinimumLength = 8)]
    public required string Password { get; init; }
}
