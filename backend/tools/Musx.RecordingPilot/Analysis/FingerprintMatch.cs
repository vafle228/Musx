using System.Numerics;

namespace Musx.RecordingPilot.Analysis;

internal sealed record FingerprintMatch(double Similarity, double OffsetSeconds)
{
    // Chromaprint algorithm 2 использует шаг 1/3 окна из 4096 отсчётов при 11 025 Гц.
    private const double StepSeconds = (4096 / 3) / (double)Signal.Rate;
    private const int MinOverlap = 32;

    public static FingerprintMatch? Compare(uint[] a, uint[] b) => Search(a, b, 16);

    public static FingerprintMatch? FindLongIntro(uint[] a, uint[] b) => Search(a, b, 48);

    private static FingerprintMatch? Search(uint[] a, uint[] b, int maxShift)
    {
        var best = -1d;
        var offset = 0;
        for (var shift = -maxShift; shift <= maxShift; shift++)
        {
            var i = Math.Max(-shift, 0);
            var j = Math.Max(shift, 0);
            var length = Math.Min(a.Length - i, b.Length - j);
            if (length < MinOverlap || length < 0.7 * Math.Min(a.Length, b.Length))
                continue;

            var errors = 0;
            for (var k = 0; k < length; k++)
                errors += BitOperations.PopCount(a[i + k] ^ b[j + k]);

            var similarity = 1 - errors / (32d * length);
            if (similarity > best || (similarity == best && Math.Abs(shift) < Math.Abs(offset)))
            {
                best = similarity;
                offset = shift;
            }
        }

        return best < 0 ? null : new FingerprintMatch(best, offset * StepSeconds);
    }
}
