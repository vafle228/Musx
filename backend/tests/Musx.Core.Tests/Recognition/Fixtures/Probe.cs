using Musx.Core.Recognition;

namespace Musx.Core.Tests.Recognition.Fixtures;

internal static class Probe
{
    private const int Rate = AudioFingerprint.SampleRate;

    public static RecordingProfile Profile(string title, AudioFingerprint fragment) =>
        new(title, "Artist", fragment.EndMs, [fragment]);

    public static AudioFingerprint Analyze(int seed = 7, int seconds = 12, int startMs = 0, double tempo = 1,
        bool spatial = false, int? mix = null, int? changeAt = null, double gain = 1)
    {
        var left = new float[(int)(Rate * seconds / tempo)];
        var right = new float[left.Length];
        var source = Signal(seed, seconds);
        var layer = mix is null ? null : Signal(mix.Value, seconds);
        for (var i = 0; i < left.Length; i++)
        {
            var sample = (int)(i * tempo);
            var value = gain * (source[sample] + (layer?[sample] ?? 0) * 0.7);
            if (changeAt != null && sample >= changeAt * Rate)
                value = 0;

            var balance = spatial ? Math.Sin(Math.Tau * i / Rate) * 0.8 : 0;
            left[i] = (float)(value * (1 - balance));
            right[i] = (float)(value * (1 + balance));
        }

        // В тестах правил можно подставить даже идеальное совпадение Chromaprint для разных сигналов.
        var random = new Random(seed);
        var values = Enumerable.Range(0, (seconds - 3) * 8).Select(_ => (uint)random.NextInt64(1L << 32)).ToArray();
        return AudioFingerprint.Extract(startMs, left, right, values);
    }

    private static float[] Signal(int seed, int seconds)
    {
        var random = new Random(seed);
        var signal = new float[Rate * seconds];
        for (var start = 0; start < signal.Length;)
        {
            var length = random.Next(2000, 6500);
            var frequency = random.Next(100, 3000);
            for (var i = 0; i < length && i + start < signal.Length; i++)
            {
                var envelope = 1 - (double)i / length;
                signal[start + i] = (float)(0.25 * envelope * Math.Sin(Math.Tau * frequency * i / Rate));
            }

            start += length;
        }

        return signal;
    }
}
