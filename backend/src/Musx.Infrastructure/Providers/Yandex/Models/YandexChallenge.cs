namespace Musx.Infrastructure.Providers.Yandex.Models;

public sealed record YandexChallenge(
    string DeviceCode, string UserCode, Uri VerificationUrl, int IntervalSeconds, int ExpiresInSeconds)
{
    public override string ToString() => nameof(YandexChallenge);
}
