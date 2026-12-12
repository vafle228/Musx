using System.Text.Json.Serialization;

namespace Musx.Infrastructure.Providers.YouTube.Models;

internal sealed class YtDlpSearchItem
{
    public string? Id { get; init; }
    public string? Title { get; init; }
    public string? Channel { get; init; }
    public string? Uploader { get; init; }
    public string? Availability { get; init; }
    public string? Description { get; init; }
    public double? Duration { get; init; }

    [JsonPropertyName("live_status")]
    public string? LiveStatus { get; init; }
}
