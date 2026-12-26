namespace Musx.RecordingPilot.Analysis;

internal sealed class Spectrum
{
    private const int FramesPerSecond = 50;
    private const int FrameSize = 2 * Signal.Rate / FramesPerSecond;
    private const int SearchRadius = 6;
    private const double MatchDistance = 0.18;
    private static readonly SpectralComparison NoOverlap = new(0, 0, 1, 1, 1, 0);

    private readonly SpectrumFrame?[] frames;
    private readonly int active;

    private Spectrum(SpectrumFrame?[] frames)
    {
        this.frames = frames;
        active = frames.Count(frame => frame is not null);
    }

    public static Spectrum Extract(Signal signal)
    {
        // Шаг 20 мс при окне 40 мс позволяет проверить и промежуточный сдвиг после декодирования.
        var count = Math.Max(0, (int)((long)signal.Length * FramesPerSecond / Signal.Rate) - 1);
        var frames = new SpectrumFrame?[count];
        for (var i = 0; i < frames.Length; i++)
        {
            var start = (int)((long)i * Signal.Rate / FramesPerSecond);
            frames[i] = SpectrumFrame.Extract(signal.Left.AsSpan(start, FrameSize), signal.Right.AsSpan(start, FrameSize));
        }

        return new Spectrum(frames);
    }

    public SpectralComparison Compare(Spectrum other, double offsetSeconds)
    {
        if (active == 0 || other.active == 0 || !double.IsFinite(offsetSeconds))
            return NoOverlap;

        // Каждый шаг отпечатка длится около 124 мс. Уточняем один общий сдвиг, не двигая отдельные фрагменты.
        var center = Math.Round(offsetSeconds * FramesPerSecond);
        if (center < -frames.Length - SearchRadius || center > other.frames.Length + SearchRadius)
            return NoOverlap;

        return Enumerable.Range((int)center - SearchRadius, 2 * SearchRadius + 1)
            .Select(shift => CompareAt(other, shift))
            .MaxBy(result => (result.CoverageA + result.CoverageB, -result.SpectralDistance, -result.StereoDistance))!;
    }

    private SpectralComparison CompareAt(Spectrum other, int shift)
    {
        var matched = 0;
        var audible = 0;
        var weight = 0d;
        var spectral = 0d;
        var stereo = 0d;
        var powerA = 0d;
        var powerB = 0d;
        var end = Math.Min(frames.Length, other.frames.Length - shift);
        for (var i = Math.Max(0, -shift); i < end; i++)
        {
            var a = frames[i];
            var b = other.frames[i + shift];
            if (a is null && b is null)
                continue;

            audible++;
            // Тишина только с одной стороны меняет огибающую, хотя сравнивать спектры в этом месте нельзя.
            powerA += a is null ? 0 : a.Level * a.Level;
            powerB += b is null ? 0 : b.Level * b.Level;
            if (a is null || b is null)
                continue;

            var distance = a.Distance(b);
            if (distance <= MatchDistance)
                matched++;

            // При затухании до тишины ошибки квантования могут преобладать над полезным сигналом.
            var level = a.Level * b.Level;
            spectral += distance * level;
            stereo += Math.Max(Math.Abs(a.Balance - b.Balance), Math.Abs(a.Width - b.Width)) * level;
            weight += level;
        }

        if (weight == 0)
            return NoOverlap;

        var envelope = Math.Sqrt(Math.Max(0, 1 - weight / Math.Sqrt(powerA * powerB)));
        return new SpectralComparison((double)matched / active, (double)matched / other.active,
            spectral / weight, stereo / weight, envelope, (double)matched / audible);
    }
}
