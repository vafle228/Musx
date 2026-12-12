using Musx.Infrastructure.Providers.Yandex.Interfaces;

namespace Musx.Infrastructure.Providers.Yandex.Models;

public sealed record YandexAccess(IYandexMusic Client, TimeSpan Lifetime)
{
    public override string ToString() => nameof(YandexAccess);
}
