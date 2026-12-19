using Musx.Core.Entities;
using Musx.Core.Playback;

namespace Musx.Core.Tests.Playback.Fixtures;

internal static class WaveData
{
    public static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-12T12:00:00Z");

    public static WaveCandidate Song(string id, string? artist = null) => new(id, artist ?? id, TrackKinds.Music);

    public static Listening Play(
        string id,
        long listened = 180_000,
        string? artist = null,
        DateTimeOffset? start = null,
        DateTimeOffset? last = null,
        string? category = null,
        string? entry = null,
        bool chosen = false,
        bool ended = false,
        bool skipped = false,
        long duration = 180_000,
        string kind = TrackKinds.Music,
        string? title = null)
    {
        var row = new Listening
        {
            Title = title ?? id,
            Artist = artist ?? id,
            TrackId = id,
            SourceId = id,
            Kind = kind,
            DurationMs = duration,
            StartedAt = start ?? Now,
            EntryId = entry,
            Explicit = chosen,
            Skipped = skipped,
            Category = category
        };
        row.TryUpdate(0, duration, listened, ended, last);

        return row;
    }

    public static IEnumerable<Listening> Intervening(int count) =>
        Enumerable.Range(0, count).Select(i => Play($"other{i}", 30_000));
}
