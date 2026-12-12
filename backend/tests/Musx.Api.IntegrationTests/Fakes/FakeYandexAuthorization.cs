using Musx.Infrastructure.Providers.Yandex.Interfaces;
using Musx.Infrastructure.Providers.Yandex.Models;

namespace Musx.Api.IntegrationTests.Fakes;

public sealed class FakeYandexAuthorization : IYandexAuthorization
{
    public FakeYandexMusic Music { get; } = new();
    public int Polls { get; private set; }
    public TaskCompletionSource? Pending { get; set; }
    public TaskCompletionSource? Resume { get; set; }

    public Task<YandexChallenge> StartAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new YandexChallenge("device-secret", "12345678", new Uri("https://ya.ru/device"), 5, 300));

    public async Task<YandexAccess?> PollAsync(string deviceCode, CancellationToken cancellationToken)
    {
        Polls++;
        Pending?.TrySetResult();
        if (Resume is not null)
            await Resume.Task.WaitAsync(cancellationToken);

        return deviceCode == "device-secret" ? new YandexAccess(Music, TimeSpan.FromHours(1)) : null;
    }
}
