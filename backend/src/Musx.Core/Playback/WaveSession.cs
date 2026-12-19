namespace Musx.Core.Playback;

internal sealed class WaveSession
{
    private const int Limit = 10;
    private const double MaxWeight = 0.3;
    private static readonly TimeSpan Timeout = TimeSpan.FromHours(2);

    private readonly Dictionary<string, double> artists = new(StringComparer.OrdinalIgnoreCase);

    public DateTimeOffset? LastSoundAt { get; }
    public double Weight { get; }

    public WaveSession(IEnumerable<WavePlay> plays, DateTimeOffset now, DateTimeOffset? moodSince)
    {
        var recent = new Queue<(WavePlay Play, double BeforeMs, double WithinMs)>();
        foreach (var play in plays)
        {
            var before = ElapsedMs(play.StartedAt - LastSoundAt);
            if (before >= Timeout.TotalMilliseconds)
                recent.Clear();

            // При продолжении обновляется время последнего звука. Время без звука
            // внутри одной позиции сохраняем и при переходе на другое устройство.
            var start = LastSoundAt > play.StartedAt ? LastSoundAt : play.StartedAt;
            var within = Math.Max(0, ElapsedMs(play.LastSoundAt - start) - play.ListenedMs.GetValueOrDefault());
            if (LastSoundAt is null || play.LastSoundAt > LastSoundAt)
                LastSoundAt = play.LastSoundAt;

            if (play.StartedAt < moodSince)
                continue;

            recent.Enqueue((play, before, within));
            if (recent.Count > Limit)
                recent.Dequeue();
        }

        if (LastSoundAt is null || now - LastSoundAt >= Timeout)
            return;

        // После возобновления музыки реакции до паузы не возвращают прежнюю силу.
        var strength = 0d;
        var signals = 0;
        var silence = ElapsedMs(now - LastSoundAt);
        foreach (var (index, item) in recent.Reverse().Index())
        {
            silence += item.WithinMs;
            if (silence >= Timeout.TotalMilliseconds)
                break;

            var remaining = 1 - silence / Timeout.TotalMilliseconds;
            var play = item.Play;
            var reaction = play.EarlySkip ? -2 : play.Weight(now) + (play.Explicit ? 1 : 0);
            if (reaction != 0)
            {
                signals++;
                strength += remaining;
                var artist = play.Track.ArtistKey;
                var freshness = 1 - (double)index / Limit;
                artists[artist] = artists.GetValueOrDefault(artist) + reaction * freshness * remaining;
            }

            silence += item.BeforeMs;
        }

        Weight = MaxWeight * strength / Limit;
        if (strength > 0)
        {
            // Доля предпочтений уже учитывает паузы. Нормируем оценку, чтобы
            // не применять одно и то же затухание дважды.
            foreach (var artist in artists.Keys)
                artists[artist] *= signals / strength;
        }
    }

    public double Score(string artist) => Math.Clamp(artists.GetValueOrDefault(artist), -4, 4);

    private static double ElapsedMs(TimeSpan? period) => Math.Max(0, period?.TotalMilliseconds ?? 0);
}
