namespace Musx.RecordingPilot.Signals;

internal static class Synthetic
{
    private const int Rate = Signal.Rate;
    private const double Slow = 0.9;
    private const float Quiet = 0.5f;
    private static readonly (int Milliseconds, float Gain)[] Reflections =
        [(43, 0.30f), (71, 0.23f), (113, 0.19f), (163, 0.15f), (229, 0.11f), (317, 0.08f)];

    public static Signal Render(int seed, string variant, int seconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seconds);

        var length = checked(seconds * Rate);
        if (variant == "other")
            return Mono(Other(seed, length));
        if (variant == "tempo")
            return Mono(Probe(seed, length, tempo: Slow));
        if (variant == "pitch")
            return Mono(Probe(seed, length, pitch: 1.08));
        if (variant == "cover")
            return Mono(Probe(seed, length, alternate: true));
        if (variant == "live")
            return Mono(Echo(Probe(seed, length, live: true)));

        var source = Probe(seed, length);
        if (variant == "spatial")
            return Pan(source);

        return Mono(variant switch
        {
            "original" => source,
            "gain" => Scale(source, Quiet),
            "silence" => [.. new float[Rate], .. source],
            "long-intro" => [.. Other(seed, 4 * Rate), .. source],
            "quantized" => Array.ConvertAll(source, x => MathF.Round(x * 128) / 128),
            "clip" => Clip(source, seed),
            "remix" => Remix(source, seed),
            "remix-copy" => Scale(Remix(source, seed), Quiet),
            "slowed-remix" => Resample(Remix(source, seed), Slow),
            "speed" => Resample(source, 1.1),
            "reverb" => Echo(source),
            "bass" => BoostBass(source),
            "mashup" => Mix(source, Other(seed, length), 0.35f),
            "quiet-layer" => Mix(source, Other(seed, length), 0.07f),
            "cut" => [.. source.AsSpan(0, length / 3), .. source.AsSpan(length / 2)],
            "censored" => Mute(source, length / 6),
            "short-mute" => Mute(source, Rate / 2),
            "remaster" => Array.ConvertAll(source, x => 0.6f * MathF.Tanh(3 * x)),
            "partial" => [.. source.AsSpan(0, length / 2), .. Other(seed, length).AsSpan(length / 2)],
            _ => throw new ArgumentException("Неизвестный вариант сигнала.", nameof(variant))
        });
    }

    // Время импульсов и частоты заданы независимо. Изменение темпа сохраняет частоты и наоборот.
    private static float[] Probe(int seed, int length, double tempo = 1, double pitch = 1,
        bool alternate = false, bool live = false)
    {
        var events = new Random(seed);
        var noise = new Random(seed ^ 0x31DA);
        var samples = new float[(int)(length / tempo)];
        for (var start = 0; start < samples.Length;)
        {
            var count = (int)(events.Next(2400, 7200) / tempo);
            var gap = events.Next(100) < 15 ? count / 3 : 0;
            var low = events.Next(60, 180);
            var middle = events.Next(240, 950);
            var high = events.Next(1050, 3300);
            var drift = events.Next(-120, 120);
            var onset = live ? noise.Next(count / 8) : 0;
            for (var i = onset; i < count - gap && start + i < samples.Length; i++)
            {
                var u = (double)i / count;
                var phase = Math.Tau * pitch * (i - onset) / Rate;
                var envelope = Math.Min(1, (i - onset) / 55.0) * (1 - u);
                var carrier = Math.Sin(phase * (middle + drift * u));
                var texture = alternate ? Math.Sin(phase * middle * 3 + carrier) : Math.Sin(phase * high);
                var burst = 0.2 * Math.Sin(phase * low) + 0.27 * carrier + 0.15 * texture;
                var hiss = (noise.NextDouble() - 0.5) * (live ? 0.2 : 0.08);
                samples[start + i] = (float)(envelope * (burst + hiss));
            }

            start += count;
        }

        return samples;
    }

    private static float[] Clip(float[] source, int seed)
    {
        var intro = Other(seed, Rate);
        for (var i = 0; i < Rate / 8; i++)
            source[source.Length / 2 + i] += intro[i] * Quiet;

        return [.. intro, .. source];
    }

    private static float[] Other(int seed, int length) => Probe(seed ^ 0x7A32F1, length);

    private static float[] Remix(float[] source, int seed) =>
        Mix(source, Probe(seed ^ 0x452A, source.Length), 0.8f);

    private static float[] Mix(float[] source, float[] layer, float gain)
    {
        for (var i = 0; i < source.Length; i++)
            source[i] = (source[i] + layer[i] * gain) / (1 + gain);

        return source;
    }

    private static float[] Resample(float[] source, double speed)
    {
        var output = new float[(int)(source.Length / speed)];
        for (var i = 0; i < output.Length; i++)
        {
            var position = i * speed;
            var index = (int)position;
            var next = Math.Min(index + 1, source.Length - 1);
            output[i] = float.Lerp(source[index], source[next], (float)(position - index));
        }

        return output;
    }

    private static float[] Echo(float[] source)
    {
        var output = Scale(source, Quiet);
        foreach (var (ms, gain) in Reflections)
        {
            var delay = Rate * ms / 1000;
            for (var i = delay; i < output.Length; i++)
                output[i] += source[i - delay] * gain * Quiet;
        }

        return output;
    }

    private static float[] BoostBass(float[] source)
    {
        var bass = 0f;
        for (var i = 0; i < source.Length; i++)
        {
            bass += 0.1f * (source[i] - bass);
            source[i] = (source[i] + 2 * bass) / 3;
        }

        return source;
    }

    private static Signal Pan(float[] source)
    {
        var right = new float[source.Length];
        for (var i = 0; i < source.Length; i++)
        {
            var pan = (float)(0.4 * Math.Sin(Math.Tau * i / (4 * Rate)));
            right[i] = source[i] * (0.5f + pan);
            source[i] *= 0.5f - pan;
        }

        return new Signal(source, right);
    }

    private static float[] Mute(float[] source, int duration)
    {
        Array.Clear(source, source.Length / 3, duration);
        return source;
    }

    private static float[] Scale(float[] source, float gain) => Array.ConvertAll(source, x => x * gain);

    private static Signal Mono(float[] source) => new(source, source);
}
