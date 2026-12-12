using Musx.Infrastructure.Providers.YouTube.Interfaces;
using Musx.Infrastructure.Providers.YouTube.Models;

namespace Musx.Api.IntegrationTests.Fakes;

public sealed class FakeYouTubeSearch : IYouTubeSearch
{
    public string? Query { get; private set; }
    public int Limit { get; private set; }
    public IReadOnlyList<YouTubeSearchResult> Results { get; set; } = [];
    public string? AlbumId { get; private set; }
    public Exception? Failure { get; set; }
    public TaskCompletionSource<CancellationToken>? Pending { get; set; }

    public async Task<YouTubeAlbum> GetAlbumAsync(string playlistId, CancellationToken cancellationToken)
    {
        AlbumId = playlistId;
        var items = await SearchAsync(playlistId, 100, cancellationToken);

        return new YouTubeAlbum("Альбом", items.ToArray());
    }

    public Task<IReadOnlyList<YouTubeSearchResult>> RadioAsync(
        string videoId, int limit, CancellationToken cancellationToken) =>
        SearchAsync(videoId, limit, cancellationToken);

    public async Task<IReadOnlyList<YouTubeSearchResult>> SearchAsync(
        string query,
        int limit,
        CancellationToken cancellationToken)
    {
        Query = query;
        Limit = limit;
        if (Failure is not null)
            throw Failure;

        if (Pending is not null)
        {
            Pending.SetResult(cancellationToken);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        return Results;
    }
}
