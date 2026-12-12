using System.Text.RegularExpressions;
using System.Web;
using Musx.Api.Exceptions;
using Musx.Api.Factories;
using Musx.Infrastructure.Providers.YouTube;

namespace Musx.Api.Mappers;

internal static partial class TrackLink
{
    public static string? GetTrackId(string query)
    {
        if (!LinkPrefix().IsMatch(query))
            return null;

        var address = query.Contains("://") ? query : "https://" + query;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var url)
            || !url.IsWellFormedOriginalString()
            || url.Scheme is not ("https" or "http")
            || !url.IsDefaultPort
            || url.UserInfo.Length != 0)
            throw new ApiException(ApiErrors.InvalidLink);

        if (url.IdnHost is "music.yandex.ru" or "music.yandex.by" or "music.yandex.kz" or "music.yandex.com" or "music.yandex.com.tr")
        {
            var path = YandexPath().Match(url.AbsolutePath);
            if (!path.Success)
                throw new ApiException(ApiErrors.InvalidLink);

            return TrackFactory.YandexPrefix + path.Groups[1].Value;
        }

        var videoId = url.IdnHost switch
        {
            "youtu.be" => url.AbsolutePath[1..],
            "youtube.com" or "www.youtube.com" or "m.youtube.com" or "music.youtube.com"
                when url.AbsolutePath == "/watch" => HttpUtility.ParseQueryString(url.Query)["v"],
            _ => null
        };

        if (!YouTubeResolver.IsValidId(videoId))
            throw new ApiException(ApiErrors.InvalidLink);

        return videoId;
    }

    [GeneratedRegex(@"^/(?:album/[1-9][0-9]{0,14}/)?track/([1-9][0-9]{0,14})/?$")]
    private static partial Regex YandexPath();

    // Ошибочные и неподдерживаемые ссылки не отправляем как текстовый запрос.
    [GeneratedRegex(@"^(?:[a-z][a-z0-9+.-]*://|https?:|//|www\.|[\w.-]+\.[\w-]+/|(?:youtube\.com|youtu\.be)\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LinkPrefix();
}
