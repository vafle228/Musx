using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Musx.Api.Models.Requests;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class SearchRequest
{
    private const int DefaultLimit = 20;

    [Required, MaxLength(2048)]
    public required string Query { get; init; }

    [RegularExpression("youtube|yandex")]
    public string? Provider { get; init; }

    [RegularExpression("youtube|yandex")]
    public string? PreferredProvider { get; init; }

    [Range(1, 100), DefaultValue(DefaultLimit)]
    public int Limit { get; init; } = DefaultLimit;
}
