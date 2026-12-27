namespace Musx.Infrastructure.Recognition.Exceptions;

internal static class AudioAnalysisErrorMessages
{
    public const string InvalidBounds = "Фрагмент выходит за границы анализа.";
    public const string UnsupportedFormat = "Неподдерживаемый формат звука.";
    public const string InsufficientAudio = "Недостаточно звука для анализа.";
    public const string InvalidChromaprint = "Утилита Chromaprint вернула неверный аудиоотпечаток.";
    public const string AnalysisFailed = "Не удалось проанализировать звуковой фрагмент.";
    public const string AnalysisTimedOut = "Превышено время анализа звука.";
    public const string FragmentUnreadable = "Аудиоутилита не смогла прочитать фрагмент.";
    public const string StartFailed = "Не удалось запустить аудиоутилиту.";
    public const string ToolUnavailable = "Аудиоутилита недоступна.";
    public const string OutputTooLarge = "Превышен размер результата аудиоутилиты.";
}
