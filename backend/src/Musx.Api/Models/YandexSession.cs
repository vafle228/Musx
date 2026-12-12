using Musx.Infrastructure.Providers.Yandex.Exceptions;
using Musx.Infrastructure.Providers.Yandex.Interfaces;

namespace Musx.Api.Models;

internal sealed class YandexSession(Guid id, IYandexMusic client)
{
    private readonly CancellationTokenSource lifetime = new();

    public Guid Id { get; } = id;
    public CancellationToken Disconnected => lifetime.Token;

    public void Disconnect() => lifetime.Cancel();

    public async Task<T> RequestAsync<T>(Func<IYandexMusic, Task<T>> request)
    {
        try
        {
            return await request(client);
        }
        catch (YandexMusicException exception) when (exception.Unauthorized)
        {
            // Запоздалый отказ старому токену не должен оборвать более новый вход.
            Disconnect();
            throw;
        }
    }
}
