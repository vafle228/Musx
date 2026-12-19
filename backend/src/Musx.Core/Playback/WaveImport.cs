namespace Musx.Core.Playback;

// У внешнего события может быть известна длина записи, но не время звучания.
public sealed record WaveImport(
    string EventId,
    WaveCandidate Track,
    long DurationMs,
    DateTimeOffset? StartedAt,
    long? ListenedMs);
