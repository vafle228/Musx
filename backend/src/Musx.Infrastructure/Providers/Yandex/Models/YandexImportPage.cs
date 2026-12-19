namespace Musx.Infrastructure.Providers.Yandex.Models;

public sealed record YandexImportPage(YandexImportItem[] Items, int Unavailable = 0, bool RateLimited = false);
