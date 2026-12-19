using System.Collections.Concurrent;
using Musx.Core.Playback;
using Musx.Infrastructure.Providers.YouTube.Interfaces;
using Musx.Infrastructure.Providers.YouTube.Models;

namespace Musx.Api.IntegrationTests.Fakes;

public sealed class WaveRadio : IYouTubeSearch
{
    public ConcurrentQueue<string> Seeds { get; } = new();
    public ConcurrentQueue<string> Queries { get; } = new();

    public Task<IReadOnlyList<YouTubeSearchResult>> RadioAsync(
        string videoId, int limit, CancellationToken cancellationToken)
    {
        Seeds.Enqueue(videoId);
        var tracks = Enumerable.Range(1, limit)
            .Select(i => new YouTubeSearchResult($"{videoId[..8]}{i:000}", $"Song {i}", $"{videoId} artist {i}",
                TimeSpan.FromMinutes(3), TrackKinds.Music)).ToArray();

        return Task.FromResult<IReadOnlyList<YouTubeSearchResult>>(tracks);
    }

    public Task<IReadOnlyList<YouTubeSearchResult>> SearchAsync(string query, int limit, CancellationToken cancellationToken)
    {
        Queries.Enqueue(query);

        return Task.FromResult<IReadOnlyList<YouTubeSearchResult>>(
            [new("byartist001", "Another song", query, TimeSpan.FromMinutes(3), TrackKinds.Music)]);
    }

    public Task<YouTubeAlbum> GetAlbumAsync(string playlistId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}
