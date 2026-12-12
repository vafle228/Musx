using Musx.Infrastructure.Providers.Yandex.Models;

namespace Musx.Infrastructure.Providers.Yandex.Interfaces;

public interface IYandexAuthorization
{
    Task<YandexChallenge> StartAsync(CancellationToken cancellationToken);
    Task<YandexAccess?> PollAsync(string deviceCode, CancellationToken cancellationToken);
}
