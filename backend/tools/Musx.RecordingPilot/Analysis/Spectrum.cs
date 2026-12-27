using Musx.Core.Recognition;

namespace Musx.RecordingPilot.Analysis;

internal sealed class Spectrum
{
    private const int FramesPerSecond = 50;
    private const int FrameSize = 2 * Signal.Rate / FramesPerSecond;
    private readonly SpectrumFrame?[] frames;

    private Spectrum(SpectrumFrame?[] frames)
    {
        this.frames = frames;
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

    public SpectralComparison Compare(Spectrum other, double offsetSeconds) =>
        SpectralComparison.Compare(frames, other.frames, offsetSeconds);
}
