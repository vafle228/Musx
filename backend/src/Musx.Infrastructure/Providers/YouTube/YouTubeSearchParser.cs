using System.Text.Json;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using Musx.Infrastructure.Providers.YouTube.Models;

namespace Musx.Infrastructure.Providers.YouTube;

public static class YouTubeSearchParser
{
    public static IReadOnlyList<YouTubeSearchResult> Parse(
        string query, string output, string? radioSeed = null, ISet<string>? closed = null)
    {
        var results = new List<YouTubeSearchResult>();
        var seen = new HashSet<string>();
        using var lines = new StringReader(output);
        while (lines.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            var item = ReadItem(line);
            if (item.Id is null || !YouTubeResolver.IsValidId(item.Id)
                || !item.CanList(closed) || string.IsNullOrWhiteSpace(item.Title)
                || item.LiveStatus is "is_live" or "is_upcoming" or "post_live")
                continue;

            if (item.Duration is not > 0 || item.Duration >= TimeSpan.MaxValue.TotalSeconds)
                continue;

            // Радио может вернуть исходную ссылку слушателя. Это не независимое подтверждение публичности.
            if (item.Id == radioSeed && item.Availability != "public")
                continue;

            var duration = TimeSpan.FromSeconds(item.Duration.Value);
            var artist = string.IsNullOrWhiteSpace(item.Channel) ? "YouTube" : item.Channel.Trim();
            var kind = YouTubeMusicFilter.Classify(query, item.Title, artist, item.Description ?? "", duration);
            if (kind is not null && seen.Add(item.Id))
                results.Add(new YouTubeSearchResult(item.Id, item.Title.Trim(), artist, duration, kind));
        }

        return results;
    }

    private static YtDlpSearchItem ReadItem(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<YtDlpSearchItem>(line, JsonSerializerOptions.Web)
                ?? throw new YouTubeException(YouTubeErrorCode.InvalidResponse);
        }
        catch (JsonException exception)
        {
            throw new YouTubeException(YouTubeErrorCode.InvalidResponse, exception);
        }
    }
}
