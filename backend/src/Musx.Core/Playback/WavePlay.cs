using Musx.Core.Entities;

namespace Musx.Core.Playback;

internal sealed record WavePlay(
    WaveCandidate Track,
    long DurationMs,
    DateTimeOffset? StartedAt,
    DateTimeOffset? LastSoundAt,
    long? ListenedMs,
    bool Explicit,
    bool Ended,
    bool Skipped,
    string? Category,
    bool External)
{
    private const int ThresholdMs = 30_000;
    private const int MixCandidateMs = 120_000;
    private const int MixFamiliarMs = 300_000;
    private const int MixWindowMs = 600_000;

    private bool Mix => Track.Kind == TrackKinds.Mix;
    private bool Complete => DurationMs > 0 && ListenedMs >= DurationMs;
    public bool AdvancesGap => ListenedMs >= ThresholdMs || Complete;
    public bool EarlySkip => Skipped && !Ended && !AdvancesGap;
    public bool Candidate => Mix ? ListenedMs >= MixCandidateMs : AdvancesGap;
    public bool ConfirmsInterest => Explicit && Ended && Complete;
    public bool Familiar => Mix ? ListenedMs >= MixFamiliarMs : DurationMs > 0 && ListenedMs >= DurationMs / 2d;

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
        foreach (var row in history.Where(row => row.StartedAt <= now).OrderBy(row => row.StartedAt))
        {
            if (row.ListenedMs == 0 && row.LastSoundAt is null && !row.Skipped && row.Category is null)
                continue;

            var last = row.LastSoundAt ?? row.StartedAt;
            if (row.EntryId is { } entry && positions.TryGetValue((entry, row.TrackId), out var index))
            {
                // Продолжение и автоповтор оставляют один сигнал с категорией первого включения.
                var first = plays[index];
                plays[index] = first with
                {
                    LastSoundAt = last > first.LastSoundAt ? last : first.LastSoundAt,
                    ListenedMs = Math.Min(first.ListenedMs.GetValueOrDefault(), long.MaxValue - row.ListenedMs)
                        + row.ListenedMs,
                    Category = first.Category ?? row.Category,
                    Ended = first.Ended || row.Ended,
                    Skipped = first.Skipped || row.Skipped
                };
                continue;
            }

            if (row.EntryId is not null)
                positions[(row.EntryId, row.TrackId)] = plays.Count;

            var recording = Recording.Identify(row.Artist, row.Title, row.DurationMs, row.Kind);
            var track = new WaveCandidate(row.TrackId, row.Artist, row.Kind, Recording: recording);
            plays.Add(new WavePlay(track, row.DurationMs, row.StartedAt, last, row.ListenedMs,
                row.Explicit, row.Ended, row.Skipped, row.Category, false));
        }

        return plays;
    }

    public static WavePlay FromImport(WaveImport row) => new(row.Track, row.DurationMs,
        row.StartedAt, null, row.ListenedMs, false, false, false, null, true);
}
