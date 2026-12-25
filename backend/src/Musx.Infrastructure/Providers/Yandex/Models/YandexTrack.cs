using Musx.Infrastructure.Providers.Models;

namespace Musx.Infrastructure.Providers.Yandex.Models;

public sealed record YandexTrack(
    string Id, string Title, string Artist, TimeSpan Duration, string? CoverUrl, PublicationDetails? Details = null);
