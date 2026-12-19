namespace Musx.Infrastructure.Providers.Yandex.Models;

public sealed record YandexImportItem(
    string Id, string Name, YandexTrack[] Tracks, DateTimeOffset? StartedAt = null, long? ListenedMs = null);
