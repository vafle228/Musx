using Musx.Infrastructure.Providers.YouTube.Models;

namespace Musx.Infrastructure.Providers.YouTube.Interfaces;

public interface IYouTubeResolver
{
    Task<YouTubeAudio> ResolveAsync(string videoId, CancellationToken cancellationToken);
}
