using Musx.Core.Playback;

namespace Musx.Core.Entities;

public sealed class Listening
{
    public Guid UserId { get; init; }
    public Guid PlayId { get; init; }
    public bool Offline { get; init; }
    public string? EntryId { get; init; }
    public bool Explicit { get; init; }
    public string? Category { get; init; }
    public bool Ended { get; set; }
    public bool Skipped { get; set; }
    public DateTimeOffset? ActivatedAt { get; init; }
    public Recording? CatalogRecording { get; init; }
    public DateTimeOffset? LastSoundAt { get; set; }
    public DateTimeOffset? ResumedAt { get; set; }
    public DateTimeOffset? SessionStartedAt { get; set; }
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
    public long[]? PlayedRangesMs { get; private set; }
    public long? MediaDurationMs { get; private set; }

    // Декодер может закончить воспроизведение раньше длительности из каталога.
    public long ResumePositionMs() => Ended || PositionMs >= DurationMs ? 0 : PositionMs;

    public Listening Snapshot() => (Listening)MemberwiseClone();

    public bool TryUpdate(int sample, long positionMs, long listenedMs, bool ended = false, DateTimeOffset? now = null,
        long[]? playedRangesMs = null, long? mediaDurationMs = null)
    {
        if (sample < Sample)
            return true;

        if (sample == Sample)
            return positionMs == PositionMs && listenedMs == ListenedMs && ended == Ended
                && playedRangesMs.AsSpan().SequenceEqual(PlayedRangesMs) && mediaDurationMs == MediaDurationMs;

        if (listenedMs < ListenedMs)
            return false;

        // Первый отчёт приходит по событию playing. Пауза и перемотка тишину не прерывают.
        if (now.HasValue && (Sample < 0 || listenedMs > ListenedMs))
        {
            // Поздняя синхронизация не прерывает тишину в день отправки отчёта.
            LastSoundAt = Offline && listenedMs < (now.Value - StartedAt).TotalMilliseconds
                ? StartedAt.AddMilliseconds(listenedMs)
                : now;
        }

        Sample = sample;
        Ended = ended;
        PositionMs = positionMs;
        ListenedMs = listenedMs;
        PlayedRangesMs = playedRangesMs;
        MediaDurationMs = mediaDurationMs;

        return true;
    }
}
