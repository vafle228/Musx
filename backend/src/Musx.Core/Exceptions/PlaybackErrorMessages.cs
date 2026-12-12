namespace Musx.Core.Exceptions;

internal static class PlaybackErrorMessages
{
    public static string Get(PlaybackErrorCode code) => code switch
    {
        PlaybackErrorCode.PreparationNotFound => "Подготовка не найдена.",
        PlaybackErrorCode.AlreadyActive => "Переход уже подтверждён.",
        PlaybackErrorCode.PreparationExpired => "Срок подготовки истёк.",
        PlaybackErrorCode.QueueChanged => "Очередь изменилась. Повторите выбор.",
        _ => throw new ArgumentOutOfRangeException(nameof(code))
    };
}
