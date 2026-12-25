using System.Text.Json;
using System.Web;
using Musx.Infrastructure.Providers.Models;
using Musx.Infrastructure.Providers.YouTube.Exceptions;
using Musx.Infrastructure.Providers.YouTube.Models;

namespace Musx.Infrastructure.Providers.YouTube;

public static class YouTubeAudioParser
{
    private const string CdnSuffix = ".googlevideo.com";
    private const string DefaultUserAgent = "Mozilla/5.0";

    public static bool IsClosed(string line) =>
        line.StartsWith("ERROR: [youtube] ", StringComparison.Ordinal)
        && (line.Contains(": Private video", StringComparison.OrdinalIgnoreCase)
            || line.Contains(": This video has been removed by the uploader", StringComparison.OrdinalIgnoreCase)
            || line.Contains(": This video has been deleted", StringComparison.OrdinalIgnoreCase));

    // При сетевом сбое и недоступном видео yt-dlp возвращает одинаковый код выхода.
    // Только явный отказ для конкретной записи позволяет сообщить, что недоступен сам трек.
    public static bool IsAudioUnavailable(string line) =>
        line.StartsWith("ERROR: [youtube] ", StringComparison.Ordinal)
        && (line.Contains(": This video is unavailable", StringComparison.OrdinalIgnoreCase)
            || line.Contains(": Video unavailable", StringComparison.OrdinalIgnoreCase)
            || line.Contains(": Private video", StringComparison.OrdinalIgnoreCase)
            || line.Contains(": Requested format is not available", StringComparison.OrdinalIgnoreCase));

    public static AudioStream Parse(string videoId, string json, DateTimeOffset now)
    {
        var metadata = ReadMetadata(json);
        if (metadata.Id != videoId || string.IsNullOrWhiteSpace(metadata.Title) || metadata.FileSize <= 0)
            throw new YouTubeException(YouTubeErrorCode.InvalidAudioStream);

        if (!double.IsFinite(metadata.Duration) || metadata.Duration <= 0 || metadata.Duration >= TimeSpan.MaxValue.TotalSeconds)
            throw new YouTubeException(YouTubeErrorCode.InvalidAudioStream);

        var userAgent = metadata.Headers?.GetValueOrDefault("User-Agent") ?? DefaultUserAgent;
        if (userAgent.Any(char.IsControl))
            throw new YouTubeException(YouTubeErrorCode.InvalidAudioStream);

        var url = ParseCdnUrl(metadata.Url);
        var expiresAt = ParseExpiry(url, now);

        return new AudioStream(
            metadata.Title,
            metadata.Artist ?? metadata.Uploader ?? "YouTube",
            TimeSpan.FromSeconds(metadata.Duration),
            url,
            metadata.FileSize,
            userAgent,
            expiresAt,
            Availability: metadata.Availability,
            Channel: metadata.Uploader);
    }

    private static YtDlpMetadata ReadMetadata(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<YtDlpMetadata>(json, JsonSerializerOptions.Web)
                ?? throw new YouTubeException(YouTubeErrorCode.InvalidResponse);
        }
        catch (JsonException exception)
        {
            throw new YouTubeException(YouTubeErrorCode.InvalidResponse, exception);
        }
    }

    private static Uri ParseCdnUrl(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var url)
            || url.Scheme != Uri.UriSchemeHttps
            || !url.IsDefaultPort
            || url.UserInfo.Length != 0
            || !url.IdnHost.EndsWith(CdnSuffix, StringComparison.OrdinalIgnoreCase))
        {
            throw new YouTubeException(YouTubeErrorCode.InvalidAudioStream);
        }

        return url;
    }

    private static DateTimeOffset ParseExpiry(Uri url, DateTimeOffset now)
    {
        var expiry = HttpUtility.ParseQueryString(url.Query)["expire"];
        if (!long.TryParse(expiry, out var seconds)
            || seconds <= now.ToUnixTimeSeconds()
            || seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
        {
            throw new YouTubeException(YouTubeErrorCode.InvalidLink);
        }

        return DateTimeOffset.FromUnixTimeSeconds(seconds);
    }
}
