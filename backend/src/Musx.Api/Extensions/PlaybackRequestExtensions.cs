using Musx.Api.Settings;

namespace Musx.Api.Extensions;

internal static class PlaybackRequestExtensions
{
    public static string GetPublicBaseUrl(this HttpRequest request, PlaybackSettings settings)
    {
        if (!string.IsNullOrEmpty(settings.PublicBaseUrl))
            return settings.PublicBaseUrl.TrimEnd('/');

        var prefix = request.Headers["X-Forwarded-Prefix"] == "/api" ? "/api" : "";

        return $"{request.Scheme}://{request.Host}{request.PathBase}{prefix}";
    }
}
