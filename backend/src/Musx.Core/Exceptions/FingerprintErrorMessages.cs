namespace Musx.Core.Exceptions;

internal static class FingerprintErrorMessages
{
    public const string InvalidStereoSignal = "Повреждён стереосигнал.";
    public const string SilentFragment = "Фрагмент не содержит слышимого сигнала.";
    public const string UnknownFormat = "Неизвестный формат аудиоотпечатка.";
    public const string InvalidLength = "Неверная длина аудиоотпечатка.";
    public const string EmptyFingerprint = "Пустой аудиоотпечаток.";
    public const string InvalidBounds = "Неверные границы аудиоотпечатка.";
    public const string InvalidWindowSize = "Для стереоокна требуется 40 мс каждого канала.";
    public const string InvalidLevel = "Некорректный уровень аудиоотпечатка.";
    public const string InvalidSpectrum = "Повреждён спектр аудиоотпечатка.";
}
