using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Musx.Api.Models.Requests;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ResetRequest
{
    [Required, EmailAddress, MaxLength(254)]
    public required string Email { get; init; }
}
