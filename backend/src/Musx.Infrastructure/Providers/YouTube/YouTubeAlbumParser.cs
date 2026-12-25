using System.Text.Json;
using Musx.Core.Playback;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using Musx.Infrastructure.Providers.YouTube.Models;

namespace Musx.Infrastructure.Providers.YouTube;

public static class YouTubeAlbumParser
{
    public const int MaxTracks = 100;
    internal const string Header = "ALBUM ";
    private const int MaxText = 256;

    public static YouTubeAlbum Parse(string playlistId, string output, ISet<string>? closed = null)
    {
        var tracks = new List<YouTubeSearchResult>();
        var seen = new HashSet<string>();
        var count = 0;
        YtDlpAlbum? album = null;
        using var lines = new StringReader(output);
        while (lines.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            if (line.StartsWith(Header, StringComparison.Ordinal))
            {
                if (album is not null)
                    throw new YouTubeException(YouTubeErrorCode.InvalidResponse);

                album = Read<YtDlpAlbum>(line[Header.Length..]);
                continue;
            }

            if (++count > MaxTracks)
                throw new YouTubeException(YouTubeErrorCode.AlbumTooLong);

            var item = Read<YtDlpSearchItem>(line);
            if (item.Id is null || !YouTubeResolver.IsValidId(item.Id)
                || !item.CanList(closed)
                || item.LiveStatus is "is_live" or "is_upcoming" or "post_live"
                || item.Duration is not > 0 || item.Duration >= TimeSpan.MaxValue.TotalSeconds
                || string.IsNullOrWhiteSpace(item.Title) || !seen.Add(item.Id))
                continue;

            var title = ReadText(item.Title);
            var artist = string.IsNullOrWhiteSpace(item.Channel) ? item.Uploader : item.Channel;
            artist = string.IsNullOrWhiteSpace(artist) ? "YouTube" : ReadText(artist);
            var duration = TimeSpan.FromSeconds(item.Duration.Value);
            var kind = YouTubeMusicFilter.Classify("", title, artist, "", duration) ?? TrackKinds.Uncertain;
            tracks.Add(new YouTubeSearchResult(item.Id, title, artist, duration, kind, item.Availability == "public"));
        }

        if (album is null || album.Id != playlistId)
            throw new YouTubeException(YouTubeErrorCode.InvalidResponse);
        if (album.Count > MaxTracks)
            throw new YouTubeException(YouTubeErrorCode.AlbumTooLong);
        if (album.Availability is not (null or "public") || tracks.Count == 0)
            throw new YouTubeException(YouTubeErrorCode.AudioUnavailable);

        return new YouTubeAlbum(ReadText(album.Title), tracks.ToArray(), album.Availability == "public");
    }

    private static string ReadText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxText || text.Any(char.IsControl))
            throw new YouTubeException(YouTubeErrorCode.InvalidResponse);

        return text.Trim();
    }

    private static T Read<T>(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(line, JsonSerializerOptions.Web)
                ?? throw new YouTubeException(YouTubeErrorCode.InvalidResponse);
        }
        catch (JsonException exception)
        {
            throw new YouTubeException(YouTubeErrorCode.InvalidResponse, exception);
        }
    }
}
