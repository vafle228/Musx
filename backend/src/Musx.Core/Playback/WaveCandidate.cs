namespace Musx.Core.Playback;

public sealed record WaveCandidate(string TrackId, string Artist, string Kind, bool Manual = false)
{
    public string ArtistKey => NormalizeArtist(Artist);

    public static string NormalizeArtist(string artist)
    {
        // YouTube в поиске отдаёт название канала, а при воспроизведении — имя артиста.
        const string TopicSuffix = " - Topic";
        var name = artist.Trim();
        return name.EndsWith(TopicSuffix, StringComparison.OrdinalIgnoreCase) ? name[..^TopicSuffix.Length] : name;
    }
}
