using Musx.Infrastructure.Providers.YouTube.Models;

namespace Musx.Infrastructure.Providers.YouTube.Interfaces;

public interface IYouTubeSearch
{
    Task<IReadOnlyList<YouTubeSearchResult>> SearchAsync(string query, int limit, CancellationToken cancellationToken);
}
