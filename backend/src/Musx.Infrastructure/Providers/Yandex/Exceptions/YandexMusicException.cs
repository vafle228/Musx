namespace Musx.Infrastructure.Providers.Yandex.Exceptions;

public sealed class YandexMusicException : Exception
{
    public YandexMusicException(bool unavailable = false, bool unauthorized = false, Exception? innerException = null,
        bool rateLimited = false)
        : base(unavailable ? "Трек недоступен в Яндекс Музыке." : "Ошибка запроса к Яндекс Музыке.", innerException)
    {
        Unavailable = unavailable;
        Unauthorized = unauthorized;
        RateLimited = rateLimited;
    }

    public bool Unavailable { get; }
    public bool Unauthorized { get; }
    public bool RateLimited { get; }
}
