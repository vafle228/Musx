using Musx.Infrastructure.Providers.Models;

namespace Musx.Infrastructure.Providers.YouTube.Interfaces;

public interface IYouTubeResolver
{
    Task<AudioStream> ResolveAsync(string videoId, CancellationToken cancellationToken);
}
