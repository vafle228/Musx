using System.Text.Json;
using Musx.Api.Factories;
using Musx.Api.Models.Responses;
using Musx.Core.Playback;

namespace Musx.Api.Models;

internal sealed record ImportedListening(Track Track, DateTimeOffset? StartedAt, long? ListenedMs)
{
    public static Dictionary<string, ImportedListening> ReadHistory(string? history) =>
        history is null ? [] : JsonSerializer.Deserialize<Dictionary<string, ImportedListening>>(history)!;

    public WaveImport ToWaveImport(string eventId) =>
        new(eventId, TrackFactory.Candidate(Track), Track.Sources[0].DurationMs, StartedAt, ListenedMs);
}
