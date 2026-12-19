using Musx.Infrastructure.Providers.Yandex.Models;
using YandexMusic.Models.Tracks;

namespace Musx.Infrastructure.Providers.Yandex;

internal static class YandexTrackMapper
{
    private const string CoverHost = "avatars.yandex.net";
    private const string CoverSize = "400x400";

    public static YandexTrack? Map(Track? track)
    {
        if (track is not { Available: true, Type: TrackType.Music }
            || !YandexMusicProvider.IsValidId(track.Id)
            || string.IsNullOrWhiteSpace(track.Title)
            || track.DurationMs <= 0 || track.DurationMs >= TimeSpan.MaxValue.TotalMilliseconds)
            return null;

        var names = (track.Artists ?? []).Select(artist => artist?.Name?.Trim()).Where(name => !string.IsNullOrWhiteSpace(name));
        var artist = string.Join(", ", names);
        if (artist.Length == 0)
            artist = string.IsNullOrWhiteSpace(track.UgcArtistName) ? "Яндекс Музыка" : track.UgcArtistName.Trim();

        var title = track.Title.Trim();
        if (!string.IsNullOrWhiteSpace(track.Version))
            title += $" ({track.Version.Trim()})";

        // PostgreSQL не принимает NUL ни в тексте, ни в строках JSONB.
        if (title.Contains('\0') || artist.Contains('\0'))
            return null;

        return new YandexTrack(track.Id, title, artist, TimeSpan.FromMilliseconds(track.DurationMs), CoverUrl(track.CoverUri));
    }

    private static string? CoverUrl(string? template)
    {
        if (string.IsNullOrWhiteSpace(template) || template.Contains('\0'))
            return null;

        var value = template.Replace("%%", CoverSize);
        if (value.StartsWith(CoverHost + "/", StringComparison.OrdinalIgnoreCase))
            value = "https://" + value;

        if (!Uri.TryCreate(value, UriKind.Absolute, out var url)
            || url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.UserInfo.Length != 0
            || !url.IdnHost.Equals(CoverHost, StringComparison.OrdinalIgnoreCase))
            return null;

        return url.AbsoluteUri;
    }
}
