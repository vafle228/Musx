using Musx.Api.Models;
using Musx.Api.Models.Responses;
using Musx.Api.Services.Interfaces;
using Musx.Core.Catalog;

namespace Musx.Api.IntegrationTests.Fakes;

public sealed class FakeMusicCatalog : IMusicCatalog
{
    public CatalogSnapshot Snapshot { get; set; } = CatalogSnapshot.Empty;
    public Track[] Publications { get; set; } = [];
    public CatalogHit[]? Hits { get; set; }
    public List<Track> Observed { get; } = [];
    public List<Track> Played { get; } = [];

    public Task<CatalogSnapshot> SnapshotAsync(CancellationToken cancellationToken) =>
        Task.FromResult(Snapshot);

    public Task<Track[]> PublicationsAsync(IEnumerable<string> trackIds, CancellationToken cancellationToken)
    {
        var ids = trackIds.ToHashSet();

        return Task.FromResult(Publications.Where(track => ids.Contains(track.TrackId)).ToArray());
    }

    public Task<CatalogHit[]?> SearchAsync(
        string query, int limit, string? provider, bool yandexConnected, CancellationToken cancellationToken) =>
        Task.FromResult(Hits);

    public void ObservePublic(IEnumerable<Track> tracks, DateTimeOffset observedAt)
    {
        // Поиск и фоновое радио могут завершиться одновременно.
        lock (Observed)
            Observed.AddRange(tracks);
    }

    public void ObservePlayback(Track track, DateTimeOffset observedAt)
    {
        // Два устройства могут запустить разные записи одновременно.
        lock (Played)
            Played.Add(track);
    }
}
