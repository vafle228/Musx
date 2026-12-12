namespace Musx.Infrastructure.Providers.Yandex.Exceptions;

public sealed class YandexMusicException : Exception
{
    public YandexMusicException(bool unavailable = false, Exception? innerException = null)
        : base(unavailable ? "Трек недоступен в Яндекс Музыке." : "Ошибка запроса к Яндекс Музыке.", innerException)
    {
        Unavailable = unavailable;
    }

    public bool Unavailable { get; }
}
