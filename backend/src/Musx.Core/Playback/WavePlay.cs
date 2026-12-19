using Musx.Core.Entities;

namespace Musx.Core.Playback;

internal sealed record WavePlay(
    WaveCandidate Track,
    long DurationMs,
    DateTimeOffset? StartedAt,
    DateTimeOffset? LastSoundAt,
    long? ListenedMs,
    bool Explicit,
    bool EarlySkip,
    string? Category,
    bool External)
{
    private const int ThresholdMs = 30_000;
    private const int MixCandidateMs = 120_000;
    private const int MixFamiliarMs = 300_000;
    private const int MixWindowMs = 600_000;
    private const int EndToleranceMs = 250;

    private long[] CycleRanges { get; init; } = [];
    private long LegacyMs { get; init; }
    private bool CompletedCycle { get; init; }
    public Recording? CatalogRecording { get; private init; }
    private bool Mix => Track.Kind == TrackKinds.Mix;
    // Клиент отмечает ранний пропуск в момент команды. Звук во время буферизации
    // следующей записи остаётся в истории, но не отменяет решение слушателя.
    public bool AdvancesGap => !EarlySkip && (DurationMs is > 0 and < ThresholdMs
        ? CompletedCycle || Add(LegacyMs, PlayedRanges.Duration(CycleRanges, DurationMs)) >= DurationMs
        : ListenedMs >= ThresholdMs || CompletedCycle);
    public bool Candidate => Mix ? !EarlySkip && ListenedMs >= MixCandidateMs : AdvancesGap;
    public bool ConfirmsInterest => Explicit && CompletedCycle;
    public bool Familiar => !EarlySkip && (Mix ? ListenedMs >= MixFamiliarMs
        : DurationMs > 0 && ListenedMs >= DurationMs / 2d);

    public double Weight(DateTimeOffset now)
    {
        if (!Candidate || DurationMs <= 0)
            return 0;

        var window = Mix ? Math.Min(DurationMs, MixWindowMs) : DurationMs;
        var fraction = Math.Min(1, (double)ListenedMs!.Value / window);
        var decay = Math.Pow(0.5, (now - (StartedAt ?? now)).TotalDays / 30);

        return 2 * fraction / (1 + 3 * (1 - fraction)) * decay;
    }

    public static IEnumerable<WavePlay> Read(IEnumerable<Listening> history, DateTimeOffset now)
    {
        var positions = new Dictionary<(string Entry, string Track), int>();
        var plays = new List<WavePlay>();
        // Порядок позиций задаёт сервер. Часы устройств могут расходиться, а первый
        // отчёт может прийти уже после следующего запуска.
        foreach (var row in history.Where(row => row.ActivatedAt.HasValue || row.StartedAt <= now)
            .OrderBy(row => row.ActivatedAt ?? row.StartedAt).ThenBy(row => row.StartedAt))
        {
            if (row.ListenedMs == 0 && row.LastSoundAt is null && !row.Skipped && row.Category is null)
                continue;

            if (row.EntryId is { } entry && positions.TryGetValue((entry, row.TrackId), out var index))
            {
                plays[index] = plays[index].Include(row);
                continue;
            }

            if (row.EntryId is not null)
                positions[(row.EntryId, row.TrackId)] = plays.Count;

            var recording = Recording.Identify(row.Artist, row.Title, row.DurationMs, row.Kind);
            var track = new WaveCandidate(row.TrackId, row.Artist, row.Kind, Recording: recording);
            var start = row.ActivatedAt ?? row.StartedAt;
            plays.Add(new WavePlay(track, row.DurationMs, start, start, 0, row.Explicit, false, row.Category, false)
                .Include(row));
        }

        return plays;
    }

    private WavePlay Include(Listening row)
    {
        var last = row.LastSoundAt ?? row.ActivatedAt ?? row.StartedAt;
        var listened = ListenedMs.GetValueOrDefault();
        var duration = row.MediaDurationMs ?? row.DurationMs;
        var ranges = PlayedRanges.Merge(CycleRanges, row.PlayedRangesMs);
        var legacy = row.PlayedRangesMs is null ? Add(LegacyMs, row.ListenedMs) : LegacyMs;
        var covered = Add(legacy, PlayedRanges.Duration(ranges, duration));
        // Декодер может закончить чуть раньше. При автоповторе отсчёт покрытия
        // начинается заново, при продолжении с другого устройства он сохраняется.
        var complete = row.Ended && duration > 0 && covered >= duration - Math.Min(EndToleranceMs, duration / 100);

        return this with
        {
            LastSoundAt = last > LastSoundAt ? last : LastSoundAt,
            ListenedMs = Add(listened, row.ListenedMs),
            CycleRanges = row.Ended ? [] : ranges,
            LegacyMs = row.Ended ? 0 : legacy,
            CompletedCycle = CompletedCycle || complete,
            CatalogRecording = CatalogRecording ?? row.CatalogRecording,
            Category = Category ?? row.Category,
            EarlySkip = row.Skipped && listened < ThresholdMs && !CompletedCycle
        };
    }

    private static long Add(long total, long value) => Math.Min(total, long.MaxValue - value) + value;

    public static WavePlay FromImport(WaveImport row) => new(row.Track, row.DurationMs,
        row.StartedAt, null, row.ListenedMs, false, false, null, true)
    {
        LegacyMs = row.ListenedMs.GetValueOrDefault()
    };
}
