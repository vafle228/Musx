namespace Musx.Core.Recognition;

internal static class ProcessingEvidence
{
    private const int MinimumWindows = 8 * SpectralComparison.FramesPerSecond;

    public static double TempoSimilarity(SpectrumFrame?[] left, SpectrumFrame?[] right, double ratio, CancellationToken token)
    {
        var n = Math.Min(left.Length, right.Length);
        if (n < MinimumWindows)
            return 0;

        // Меняем шкалу времени всей записи. Считаем корреляцию огибающих без постоянной составляющей.
        var sumA = 0d;
        var sumB = 0d;
        var powerA = 0d;
        var powerB = 0d;
        var cross = 0d;
        var samePitch = 0d;
        var resampled = 0d;
        var expectedShift = 3 * Math.Log2(ratio);
        var scaleA = Math.Max(1, ratio);
        var scaleB = Math.Max(1, 1 / ratio);
        for (var i = 0; i < n; i++)
        {
            if ((i & 4095) == 0)
                token.ThrowIfCancellationRequested();

            var a = Level(left, i, scaleA);
            var b = Level(right, i, scaleB);
            sumA += a;
            sumB += b;
            powerA += a * a;
            powerB += b * b;
            cross += a * b;
            var first = left[Math.Min(left.Length - 1, (int)(i * scaleA))];
            var second = right[Math.Min(right.Length - 1, (int)(i * scaleB))];
            if (first is null || second is null)
                continue;

            // Менять темп можно с сохранением высоты или вместе с частотой всей фонограммы.
            var pitch = second.CenterBand() - first.CenterBand();
            samePitch += a * b * Math.Abs(pitch);
            resampled += a * b * Math.Abs(pitch - expectedShift);
        }

        var varianceA = powerA - sumA * sumA / n;
        var varianceB = powerB - sumB * sumB / n;
        if (varianceA <= 0.05 * powerA || varianceB <= 0.05 * powerB || Math.Min(samePitch, resampled) > 0.8 * cross)
            return 0;

        return Math.Clamp((cross - sumA * sumB / n) / Math.Sqrt(varianceA * varianceB), 0, 1);
    }

    private static double Level(SpectrumFrame?[] frames, int i, double scale)
    {
        // Центр первого окна отстоит от начала на один шаг.
        var position = Math.Min(frames.Length - 1, (i + 1d) * scale - 1);
        var start = (int)position;
        var end = Math.Min(start + 1, frames.Length - 1);
        return double.Lerp(frames[start]?.Level ?? 0, frames[end]?.Level ?? 0, position - start);
    }

    public static double LayerSimilarity(SpectrumFrame?[] left, SpectrumFrame?[] right, CancellationToken token)
    {
        var n = Math.Min(left.Length, right.Length);
        if (n < MinimumWindows)
            return 0;

        // Ищем дорожку, доля которой меняется от окна к окну. Постоянный фон в каждой полосе исключаем.
        var cross = 0d;
        var powerA = 0d;
        var powerB = 0d;
        for (var band = 0; band < SpectrumFrame.BandCount; band++)
        {
            token.ThrowIfCancellationRequested();
            var sumA = 0d;
            var sumB = 0d;
            for (var i = 0; i < n; i++)
            {
                var a = left[i]?.BandLevel(band) ?? 0;
                var b = right[i]?.BandLevel(band) ?? 0;
                sumA += a;
                sumB += b;
                powerA += a * a;
                powerB += b * b;
                cross += a * b;
            }

            powerA -= sumA * sumA / n;
            powerB -= sumB * sumB / n;
            cross -= sumA * sumB / n;
        }

        if (powerA < 1e-6 || powerB < 1e-6)
            return 0;

        return Math.Clamp(cross / Math.Sqrt(powerA * powerB), 0, 1);
    }
}
