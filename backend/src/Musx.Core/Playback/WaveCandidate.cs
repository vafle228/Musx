using Musx.Core.Catalog;

namespace Musx.Core.Playback;

public sealed record WaveCandidate(string TrackId, string Artist, string Kind, bool Manual = false, Recording? Recording = null)
{
    public string ArtistKey => NormalizeArtist(Artist);

    public bool SameRecording(WaveCandidate other) =>
        TrackId == other.TrackId || Recording?.Matches(other.Recording) == true;

    public bool SameRecording(WaveCandidate other, CatalogSnapshot catalog) =>
        catalog.Same(TrackId, other.TrackId) ?? SameRecording(other);

    public static string NormalizeArtist(string artist)
    {
        // YouTube в поиске отдаёт название канала, а при воспроизведении — имя артиста.
        const string TopicSuffix = " - Topic";
        var name = artist.Trim();
        return name.EndsWith(TopicSuffix, StringComparison.OrdinalIgnoreCase) ? name[..^TopicSuffix.Length] : name;
    }
}
