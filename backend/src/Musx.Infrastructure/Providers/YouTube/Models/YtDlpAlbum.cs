using System.Text.Json.Serialization;

namespace Musx.Infrastructure.Providers.YouTube.Models;

internal sealed class YtDlpAlbum
{
    public string? Id { get; init; }
    public string? Title { get; init; }
    public string? Availability { get; init; }

    [JsonPropertyName("playlist_count")]
    public int? Count { get; init; }
}
