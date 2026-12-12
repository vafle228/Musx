using Musx.Infrastructure.Providers.Yandex.Interfaces;

namespace Musx.Api.Models;

internal sealed record YandexSession(Guid Id, IYandexMusic Client)
{
    private readonly CancellationTokenSource lifetime = new();

    public CancellationToken Disconnected => lifetime.Token;

    public void Disconnect() => lifetime.Cancel();
}
