using Musx.Core.Playback;

namespace Musx.Core.Entities;

public sealed class Listening
{
    public Guid UserId { get; init; }
    public Guid PlayId { get; init; }
    public required string TrackId { get; init; }
    public required string SourceId { get; init; }
    public string? CoverUrl { get; init; }
    public required string Title { get; init; }
    public required string Artist { get; init; }
    public string Kind { get; set; } = TrackKinds.Uncertain;
    public long DurationMs { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public int Sample { get; private set; } = -1;
    public long PositionMs { get; private set; }
    public long ListenedMs { get; private set; }

    // Декодер может закончить воспроизведение раньше длительности из каталога.
    public long ResumePositionMs(bool ended) => ended || PositionMs >= DurationMs ? 0 : PositionMs;

    public bool TryUpdate(int sample, long positionMs, long listenedMs)
    {
        if (sample < Sample)
            return true;

        if (sample == Sample)
            return positionMs == PositionMs && listenedMs == ListenedMs;

        if (listenedMs < ListenedMs)
            return false;

        Sample = sample;
        PositionMs = positionMs;
        ListenedMs = listenedMs;

        return true;
    }
}
