using Musx.Api.Models;
using Musx.Api.Models.Responses;
using Musx.Core.Catalog;

namespace Musx.Api.Services.Interfaces;

public interface IMusicCatalog
{
    Task<CatalogSnapshot> SnapshotAsync(CancellationToken cancellationToken);
    Task<Track[]> PublicationsAsync(IEnumerable<string> trackIds, CancellationToken cancellationToken);
    Task<CatalogHit[]?> SearchAsync(
        string query, int limit, string? provider, bool yandexConnected, CancellationToken cancellationToken);
    void ObservePublic(IEnumerable<Track> tracks, DateTimeOffset observedAt);
    void ObservePlayback(Track track, DateTimeOffset observedAt);
}
