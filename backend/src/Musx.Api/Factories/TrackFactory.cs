using Musx.Api.Models.Responses;
using Musx.Infrastructure.Providers.YouTube.Models;

namespace Musx.Api.Factories;

internal static class TrackFactory
{
    public static Track Create(string videoId, YouTubeAudio audio) =>
        Create(videoId, audio.Title, audio.Artist, audio.Duration, "uncertain");

    public static Track Create(YouTubeSearchResult result) =>
        Create(result.VideoId, result.Title, result.Artist, result.Duration, result.Kind);

    private static Track Create(string videoId, string title, string artist, TimeSpan duration, string kind)
    {
        var source = new Source("yt_" + videoId, (long)duration.TotalMilliseconds);

        return new Track(videoId, title, artist, source.SourceId, [source], kind);
    }
}
