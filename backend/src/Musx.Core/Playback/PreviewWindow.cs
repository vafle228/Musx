namespace Musx.Core.Playback;

public readonly record struct PreviewWindow(double StartSeconds, double DurationSeconds)
{
    private const double MaxDuration = 15;
    private const double SongStart = 30;
    private const double LongTrackThreshold = 10 * 60;

    public static PreviewWindow ForTrack(TimeSpan duration)
    {
        var seconds = duration.TotalSeconds;
        var start = seconds switch
        {
            <= MaxDuration => 0,
            < SongStart + MaxDuration => (seconds - MaxDuration) / 2,
            <= LongTrackThreshold => SongStart,
            _ => seconds / 10
        };

        return new PreviewWindow(start, Math.Min(seconds, MaxDuration));
    }
}
