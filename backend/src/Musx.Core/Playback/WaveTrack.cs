namespace Musx.Core.Playback;

internal sealed class WaveTrack
{
    private HashSet<DateOnly>? externalDays;
    private int qualifyingPlays;
    private int skips;
    private int familiarityPlays;
    private double interest;
    private double weakInterest;
    private bool familiar;

    public string Artist { get; }
    public bool Liked { get; set; }
    public bool Excluded { get; set; }
    public int LastPlay { get; private set; } = -1;
    public int LastQualifyingPlay { get; private set; } = -1;
    public DateTimeOffset? LastHeardAt { get; private set; }
    public bool Confirmed => qualifyingPlays >= 2;
    public double Preference => (Liked ? 3 : 0) + weakInterest + interest;
    public string Category => Liked ? WaveCategories.Favorite : familiar ? WaveCategories.Familiar : WaveCategories.New;

    public WaveTrack(string artist)
    {
        Artist = artist;
    }

    public void Listen(WavePlay play, int position, DateTimeOffset now)
    {
        if (play.ListenedMs is null)
        {
            externalDays ??= [];
            if (play.StartedAt is { } time)
                externalDays.Add(DateOnly.FromDateTime(time.Date));

            familiar |= externalDays.Count >= 3;
            weakInterest = 0.05;
            return;
        }

        if (play.StartedAt.HasValue && (!play.External || play.ListenedMs > 0))
        {
            LastPlay = position;
            LastHeardAt = play.LastSoundAt ?? play.StartedAt;
            if (play.AdvancesGap)
                LastQualifyingPlay = position;
        }

        familiar |= play.Familiar;
        if (play.EarlySkip)
        {
            skips++;
            if (skips >= (Confirmed ? 5 : 2))
            {
                skips = 0;
                qualifyingPlays = 0;
                interest = 0;
            }

            return;
        }

        if (play.Familiar || play.Track.Kind != TrackKinds.Mix && play.Candidate)
            skips = 0;

        if (!play.Candidate)
            return;

        if (play.Track.Kind != TrackKinds.Mix)
        {
            familiarityPlays++;
            familiar |= familiarityPlays >= 2;
        }

        qualifyingPlays = play.ConfirmsInterest ? 2 : qualifyingPlays + 1;
        interest += play.Weight(now);
    }
}
