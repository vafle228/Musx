using Musx.Infrastructure.Providers.YouTube.Models;

namespace Musx.Infrastructure.Providers.YouTube.Interfaces;

public interface IYouTubeSearch
{
    Task<IReadOnlyList<YouTubeSearchResult>> SearchAsync(string query, int limit, CancellationToken cancellationToken);

    Task<IReadOnlyList<YouTubeSearchResult>> RadioAsync(string videoId, int limit, CancellationToken cancellationToken);

    Task<YouTubeAlbum> GetAlbumAsync(string playlistId, CancellationToken cancellationToken);
}
