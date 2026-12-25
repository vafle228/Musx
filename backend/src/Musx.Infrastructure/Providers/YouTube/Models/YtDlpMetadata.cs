using System.Text.Json.Serialization;

namespace Musx.Infrastructure.Providers.YouTube.Models;

internal sealed class YtDlpMetadata
{
    public string? Id { get; init; }
    public string? Title { get; init; }
    public string? Artist { get; init; }
    public string? Uploader { get; init; }
    public string? Availability { get; init; }
    public double Duration { get; init; }
    public long FileSize { get; init; }
    public string? Url { get; init; }

    [JsonPropertyName("http_headers")]
    public Dictionary<string, string>? Headers { get; init; }
}
