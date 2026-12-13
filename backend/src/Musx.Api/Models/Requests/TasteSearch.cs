using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Musx.Api.Models.Requests;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class TasteSearch
{
    [Required(AllowEmptyStrings = true), MaxLength(2048)]
    public required string Query { get; init; }
}
