using Musx.Api.Models.Responses;
using Musx.Core.Playback;
using Musx.Infrastructure.Providers.Models;
using Musx.Infrastructure.Providers.Yandex;
using Musx.Infrastructure.Providers.Yandex.Models;
using Musx.Infrastructure.Providers.YouTube;
using Musx.Infrastructure.Providers.YouTube.Models;

namespace Musx.Api.Factories;

internal static class TrackFactory
{
    // Двоеточие не входит в алфавит ID YouTube. Уже сохранённые ID остаются без префикса.
    public const string YandexPrefix = "ym:";

    public static bool IsYandex(string id) => id.StartsWith(YandexPrefix, StringComparison.Ordinal);

    public static bool IsValidId(string? id) => YouTubeResolver.IsValidId(id)
        || id is not null && IsYandex(id) && YandexMusicProvider.IsValidId(id[YandexPrefix.Length..]);

    public static string SourceId(string id) => IsYandex(id) ? "ym_" + id[YandexPrefix.Length..] : "yt_" + id;

    public static WaveCandidate Candidate(Track track) =>
        new(track.TrackId, track.Artist, track.Kind, Recording: Recording.Identify(
            track.Artist, track.Title, track.Sources[0].DurationMs, track.Kind));

    public static Track Create(string id, AudioStream audio) =>
        Create(id, audio.Title, audio.Artist, audio.Duration, IsYandex(id) ? TrackKinds.Music : TrackKinds.Uncertain,
            audio.Channel) with { CoverUrl = audio.CoverUrl, Availability = audio.Availability };

    public static Track Create(YouTubeSearchResult result) =>
        Create(result.VideoId, result.Title, result.Artist, result.Duration, result.Kind,
            result.Artist == "YouTube" ? null : result.Artist);

    public static Track Create(YandexTrack result) =>
        Create(YandexPrefix + result.Id, result.Title, result.Artist, result.Duration, TrackKinds.Music)
            with { CoverUrl = result.CoverUrl, Details = result.Details };

    public static Track Create(string id, string title, string artist, TimeSpan duration, string kind, string? channel = null)
    {
        var source = new Source(SourceId(id), (long)duration.TotalMilliseconds, IsYandex(id) ? "yandex" : "youtube",
            Channel: channel);

        return new Track(id, title, artist, source.SourceId, [source], kind);
    }
}
