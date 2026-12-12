namespace Musx.Infrastructure.Providers.YouTube.Exceptions;

internal static class MediaErrorMessages
{
    public const string PrefixUnavailable = "Не удалось прочитать начало записи.";
    public const string FragmentUnavailable = "Не удалось получить фрагмент записи.";
    public const string UnexpectedRange = "Сервер вернул неверный диапазон аудио.";
    public const string TruncatedRange = "Сервер вернул неполный фрагмент аудио.";
}
