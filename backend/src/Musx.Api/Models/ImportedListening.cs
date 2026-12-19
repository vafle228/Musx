using System.Text.Json;
using Musx.Api.Models.Responses;

namespace Musx.Api.Models;

internal sealed record ImportedListening(Track Track, DateTimeOffset? StartedAt, long? ListenedMs)
{
    public static Dictionary<string, ImportedListening> ReadHistory(string? history) =>
        history is null ? [] : JsonSerializer.Deserialize<Dictionary<string, ImportedListening>>(history)!;
}
