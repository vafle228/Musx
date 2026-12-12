using Musx.Infrastructure.Providers.Yandex.Interfaces;
using Musx.Infrastructure.Providers.Yandex.Models;
using YandexMusic;
using YandexMusic.Authentication;
using YandexMusicException = Musx.Infrastructure.Providers.Yandex.Exceptions.YandexMusicException;

namespace Musx.Infrastructure.Providers.Yandex;

public sealed class YandexAuthorization : IYandexAuthorization
{
    public const string ClientName = "YandexMusic";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static readonly DeviceAuthOptions Options = new() { DeviceName = "MusX" };

    private readonly Func<HttpClient> createClient;
    private readonly TimeProvider clock;

    public YandexAuthorization(Func<HttpClient> createClient, TimeProvider clock)
    {
        this.createClient = createClient;
        this.clock = clock;
    }

    public async Task<YandexChallenge> StartAsync(CancellationToken cancellationToken)
    {
        var code = await RequestAsync((auth, ct) => auth.RequestDeviceCodeAsync(Options, ct), cancellationToken);
        if (string.IsNullOrWhiteSpace(code.UserCode) || code.ExpiresIn <= 0
            || !Uri.TryCreate(code.VerificationUrl, UriKind.Absolute, out var url)
            || url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.UserInfo.Length != 0
            || url.IdnHost is not ("ya.ru" or "passport.yandex.ru" or "oauth.yandex.ru"
                or "passport.yandex.com" or "oauth.yandex.com"))
            throw new YandexMusicException();

        return new YandexChallenge(code.Code, code.UserCode, url, Math.Max(1, code.Interval), code.ExpiresIn);
    }

    public async Task<YandexAccess?> PollAsync(string deviceCode, CancellationToken cancellationToken)
    {
        var token = await RequestAsync((auth, ct) => auth.PollDeviceTokenAsync(deviceCode, Options, ct), cancellationToken);
        if (token is null)
            return null;

        var client = new YandexMusicProvider(createClient(), token.AccessToken, clock);
        var lifetime = TimeSpan.FromSeconds(token.ExpiresIn ?? int.MaxValue);

        return new YandexAccess(client, lifetime);
    }

    private static async Task<T> RequestAsync<T>(
        Func<IAuthenticationClient, CancellationToken, Task<T>> request, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            await using var client = new YandexMusicClient();

            return await request(client.Authentication, timeout.Token);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
            exception is HttpRequestException or IOException or OperationCanceledException or YandexMusicAuthenticationException)
        {
            throw new YandexMusicException(innerException: exception);
        }
    }
}
