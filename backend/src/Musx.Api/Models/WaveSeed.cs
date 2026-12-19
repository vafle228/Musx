using Musx.Api.Models.Responses;
using Musx.Core.Playback;

namespace Musx.Api.Models;

// У исполнителя в примерах хранится одна из его песен. После «Не моё» ищем по имени, без радио этой записи.
internal sealed record WaveSeed(Track Track, bool ArtistOnly = false)
{
    public string Artist => ArtistOnly ? WaveCandidate.NormalizeArtist(Track.Artist) : Track.Artist;
    public string? RadioId => ArtistOnly ? null : Track.TrackId;
    public string Key => RadioId ?? $"artist:{Artist}";
}
