using Musx.Infrastructure.Providers.Models;
using Musx.Infrastructure.Providers.Yandex.Models;

namespace Musx.Infrastructure.Providers.Yandex.Interfaces;

public interface IYandexMusic
{
    Task<YandexImportPage> ImportAsync(string category, CancellationToken cancellationToken);

    Task<YandexTrack[]> SearchAsync(string query, int limit, CancellationToken cancellationToken);

    Task<YandexTrack[]> SimilarAsync(string id, int limit, CancellationToken cancellationToken);

    Task<YandexTrack> GetAsync(string id, CancellationToken cancellationToken);

    Task<AudioStream> ResolveAsync(string id, CancellationToken cancellationToken);
}
