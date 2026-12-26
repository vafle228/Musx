using System.Numerics;

namespace Musx.RecordingPilot.Analysis;

internal sealed class SpectrumFrame
{
    private const int Size = 512;
    private const double SilencePower = 1e-6;
    private static readonly Complex[] Roots = Enumerable.Range(0, Size / 2)
        .Select(i => Complex.FromPolarCoordinates(1, -Math.Tau * i / Size)).ToArray();
    private static readonly int[] Bands = Enumerable.Range(1, Size / 2 - 1)
        .Select(bin => (int)(3 * Math.Log2(bin))).ToArray();

    private readonly double[] amplitudes;

    public double Balance { get; }
    public double Width { get; }
    public double Level { get; }

    private SpectrumFrame(double[] amplitudes, double balance, double width, double level)
    {
        this.amplitudes = amplitudes;
        Balance = balance;
        Width = width;
        Level = level;
    }

    public static SpectrumFrame? Extract(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        // Постоянное смещение нуля иначе даст спектр на границе окна и заполнения нулями.
        var mean = Complex.Zero;
        for (var i = 0; i < left.Length; i++)
            mean += new Complex(left[i], right[i]);
        mean /= left.Length;

        Span<Complex> data = stackalloc Complex[Size];
        data[left.Length..].Clear();
        var leftPower = 0d;
        var rightPower = 0d;
        var cross = 0d;
        for (var i = 0; i < left.Length; i++)
        {
            var l = left[i] - mean.Real;
            var r = right[i] - mean.Imaginary;
            leftPower += l * l;
            rightPower += r * r;
            cross += l * r;
            data[i] = new Complex(l, r);
        }

        var power = leftPower + rightPower;
        if (!double.IsFinite(power) || power < 2 * left.Length * SilencePower)
            return null;

        // В одном БПФ совмещены два канала. Сумма мощностей симметричных частот исключает перекрёстные члены.
        Transform(data);
        var bands = new double[Bands[^1] + 1];
        for (var bin = 1; bin < Size / 2; bin++)
            bands[Bands[bin - 1]] += Power(data[bin]) + Power(data[Size - bin]);

        var total = bands.Sum();
        for (var i = 0; i < bands.Length; i++)
            bands[i] = Math.Sqrt(bands[i] / total);

        return new SpectrumFrame(bands, leftPower / power, Math.Clamp(0.5 - cross / power, 0, 1), Math.Sqrt(power));
    }

    public double Distance(SpectrumFrame other)
    {
        var sum = 0d;
        for (var i = 0; i < amplitudes.Length; i++)
        {
            var difference = amplitudes[i] - other.amplitudes[i];
            sum += difference * difference;
        }

        return Math.Min(1, Math.Sqrt(sum / 2));
    }

    private static double Power(Complex value) => value.Real * value.Real + value.Imaginary * value.Imaginary;

    private static void Transform(Span<Complex> data)
    {
        var reversed = 0;
        for (var i = 1; i < Size; i++)
        {
            var bit = Size / 2;
            while ((reversed & bit) != 0)
            {
                reversed ^= bit;
                bit >>= 1;
            }
            reversed |= bit;
            if (i < reversed)
                (data[i], data[reversed]) = (data[reversed], data[i]);
        }

        for (var width = 2; width <= Size; width *= 2)
        {
            for (var start = 0; start < Size; start += width)
            {
                for (var i = 0; i < width / 2; i++)
                {
                    var even = data[start + i];
                    var odd = data[start + i + width / 2] * Roots[i * Size / width];
                    data[start + i] = even + odd;
                    data[start + i + width / 2] = even - odd;
                }
            }
        }
    }
}
