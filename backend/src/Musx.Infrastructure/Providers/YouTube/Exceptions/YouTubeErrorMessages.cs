namespace Musx.Infrastructure.Providers.YouTube.Exceptions;

internal static class YouTubeErrorMessages
{
    public static string Get(YouTubeErrorCode code) => code switch
    {
        YouTubeErrorCode.InvalidVideoId => "Некорректный идентификатор видео YouTube.",
        YouTubeErrorCode.StartFailed => "Не удалось запустить yt-dlp на сервере.",
        YouTubeErrorCode.AudioUnavailable => "Не удалось получить звук с YouTube.",
        YouTubeErrorCode.SearchUnavailable => "Поиск YouTube временно недоступен.",
        YouTubeErrorCode.InvalidResponse => "Не удалось прочитать ответ yt-dlp.",
        YouTubeErrorCode.InvalidAudioStream => "YouTube не вернул подходящий аудиопоток.",
        YouTubeErrorCode.InvalidLink => "Ссылка YouTube недействительна. Попробуйте ещё раз.",
        _ => throw new ArgumentOutOfRangeException(nameof(code), code, null)
    };
}
