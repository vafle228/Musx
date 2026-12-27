namespace Musx.Core.Recognition;

public sealed record SpectralComparison(double CoverageA, double CoverageB, double SpectralDistance,
    double StereoDistance, double EnvelopeDistance, double OverlapSimilarity)
{
    internal int LongestDifferenceMs { get; init; }
    internal const int FramesPerSecond = 50;
    private const int SearchRadius = 6;
    private const double MatchDistance = 0.18;
    private static readonly SpectralComparison NoOverlap = new(0, 0, 1, 1, 1, 0);

    public static SpectralComparison Compare(SpectrumFrame?[] frames, SpectrumFrame?[] other, double offsetSeconds,
        CancellationToken cancellationToken = default)
    {
        var active = frames.Count(frame => frame is not null);
        var otherActive = other.Count(frame => frame is not null);
        if (active == 0 || otherActive == 0 || !double.IsFinite(offsetSeconds))
            return NoOverlap;

        // Каждый шаг отпечатка длится около 124 мс. Уточняем один общий сдвиг, не двигая отдельные фрагменты.
        var center = Math.Round(offsetSeconds * FramesPerSecond);
        if (center < -frames.Length - SearchRadius || center > other.Length + SearchRadius)
            return NoOverlap;

        return Enumerable.Range((int)center - SearchRadius, 2 * SearchRadius + 1)
            .Select(shift => CompareAt(frames, other, active, otherActive, shift, cancellationToken))
            .MaxBy(result => (result.CoverageA + result.CoverageB, -result.SpectralDistance, -result.StereoDistance))!;
    }

    private static SpectralComparison CompareAt(SpectrumFrame?[] frames, SpectrumFrame?[] other, int active,
        int otherActive, int shift, CancellationToken cancellationToken)
    {
        var matched = 0;
        var audible = 0;
        var consecutive = 0;
        var longest = 0;
        var weight = 0d;
        var spectral = 0d;
        var stereo = 0d;
        var powerA = 0d;
        var powerB = 0d;
        var end = Math.Min(frames.Length, other.Length - shift);
        for (var i = Math.Max(0, -shift); i < end; i++)
        {
            if ((i & 4095) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            var a = frames[i];
            var b = other[i + shift];
            if (a is null && b is null)
            {
                consecutive = 0;
                continue;
            }

            audible++;
            // Тишина только с одной стороны меняет огибающую, хотя сравнивать спектры в этом месте нельзя.
            powerA += a is null ? 0 : a.Level * a.Level;
            powerB += b is null ? 0 : b.Level * b.Level;
            if (a is null || b is null)
            {
                longest = Math.Max(longest, ++consecutive);
                continue;
            }

            var distance = a.Distance(b);
            if (distance <= MatchDistance)
            {
                matched++;
                consecutive = 0;
            }
            else
                longest = Math.Max(longest, ++consecutive);

            // При затухании до тишины ошибки квантования могут преобладать над полезным сигналом.
            var level = a.Level * b.Level;
            spectral += distance * level;
            stereo += Math.Max(Math.Abs(a.Balance - b.Balance), Math.Abs(a.Width - b.Width)) * level;
            weight += level;
        }

        if (weight == 0)
            return NoOverlap;

        var envelope = Math.Sqrt(Math.Max(0, 1 - weight / Math.Sqrt(powerA * powerB)));
        return new SpectralComparison((double)matched / active, (double)matched / otherActive,
            spectral / weight, stereo / weight, envelope, (double)matched / audible)
        {
            LongestDifferenceMs = longest * 1000 / FramesPerSecond
        };
    }
}
