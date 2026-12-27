using Musx.Core.Exceptions;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Musx.Core.Recognition;

public sealed class AudioFingerprint
{
    public const int SampleRate = 11_025;
    public const int MinimumSeconds = 4;
    public const int MaximumSeconds = 180;
    private const int FramesPerSecond = SpectralComparison.FramesPerSecond;
    internal const int WindowSize = 2 * SampleRate / FramesPerSecond;
    private const int StartOffset = 4;
    private const int SamplesOffset = StartOffset + sizeof(int);
    private const int ChromaprintCountOffset = SamplesOffset + sizeof(int);
    private const int HeaderSize = ChromaprintCountOffset + sizeof(int);
    private const int KeyCount = 24;

    internal uint[] Chromaprint { get; }
    internal SpectrumFrame?[] Frames { get; }
    private readonly int samples;

    public int StartMs { get; }
    public int EndMs => StartMs + (int)Math.Ceiling(samples * 1000d / SampleRate);

    // Отбираем устойчивое подмножество значений независимо от позиции внутри фрагмента.
    // Совпадение ключа только допускает пару к проверке, вывод делаем по полным последовательностям.
    public int[] Keys => Chromaprint.Select(value => (int)(value & 0x00ffffff))
        .Distinct().Order().Take(KeyCount).ToArray();

    private AudioFingerprint(int startMs, int samples, uint[] chromaprint, SpectrumFrame?[] frames)
    {
        StartMs = startMs;
        this.samples = samples;
        Chromaprint = chromaprint;
        Frames = frames;
    }

    public static AudioFingerprint Extract(int startMs, ReadOnlySpan<float> left, ReadOnlySpan<float> right,
        ReadOnlySpan<uint> chromaprint, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Validate(startMs, left.Length, chromaprint.Length);
        if (left.Length != right.Length || !ValidChannel(left) || !ValidChannel(right))
            throw new InvalidDataException(FingerprintErrorMessages.InvalidStereoSignal);

        var frames = new SpectrumFrame?[FrameCount(left.Length)];
        for (var i = 0; i < frames.Length; i++)
        {
            if ((i & 63) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            var offset = i * SampleRate / FramesPerSecond;
            frames[i] = SpectrumFrame.Extract(left.Slice(offset, WindowSize), right.Slice(offset, WindowSize));
        }

        if (frames.All(frame => frame is null))
            throw new InvalidDataException(FingerprintErrorMessages.SilentFragment);

        return new AudioFingerprint(startMs, left.Length, chromaprint.ToArray(), frames);
    }

    // MXF1, начало в мс, число отсчётов на канал, число значений Chromaprint (все числа 32-bit LE).
    // За ними подряд идут uint32 LE algorithm 2 и 28-байтовые окна спектра с шагом 20 мс.
    public byte[] Encode()
    {
        var bytes = new byte[HeaderSize + Chromaprint.Length * sizeof(uint) + Frames.Length * SpectrumFrame.EncodedSize];
        "MXF1"u8.CopyTo(bytes);
        WriteInt32LittleEndian(bytes.AsSpan(StartOffset), StartMs);
        WriteInt32LittleEndian(bytes.AsSpan(SamplesOffset), samples);
        WriteInt32LittleEndian(bytes.AsSpan(ChromaprintCountOffset), Chromaprint.Length);

        var body = bytes.AsSpan(HeaderSize);
        foreach (var value in Chromaprint)
        {
            WriteUInt32LittleEndian(body, value);
            body = body[sizeof(uint)..];
        }

        foreach (var frame in Frames)
        {
            frame?.Write(body[..SpectrumFrame.EncodedSize]);
            body = body[SpectrumFrame.EncodedSize..];
        }

        return bytes;
    }

    public static AudioFingerprint Decode(byte[] bytes)
    {
        if (bytes.Length < HeaderSize || !bytes.AsSpan().StartsWith("MXF1"u8))
            throw new InvalidDataException(FingerprintErrorMessages.UnknownFormat);

        var startMs = ReadInt32LittleEndian(bytes.AsSpan(StartOffset));
        var sampleCount = ReadInt32LittleEndian(bytes.AsSpan(SamplesOffset));
        var count = ReadInt32LittleEndian(bytes.AsSpan(ChromaprintCountOffset));
        Validate(startMs, sampleCount, count);

        var frameCount = FrameCount(sampleCount);
        var body = bytes.AsSpan(HeaderSize);
        if (body.Length != count * sizeof(uint) + frameCount * SpectrumFrame.EncodedSize)
            throw new InvalidDataException(FingerprintErrorMessages.InvalidLength);

        var values = new uint[count];
        for (var i = 0; i < count; i++)
        {
            values[i] = ReadUInt32LittleEndian(body);
            body = body[sizeof(uint)..];
        }

        var frames = new SpectrumFrame?[frameCount];
        for (var i = 0; i < frames.Length; i++)
        {
            frames[i] = SpectrumFrame.Read(body[..SpectrumFrame.EncodedSize]);
            body = body[SpectrumFrame.EncodedSize..];
        }

        if (frames.All(frame => frame is null))
            throw new InvalidDataException(FingerprintErrorMessages.EmptyFingerprint);

        return new AudioFingerprint(startMs, sampleCount, values, frames);
    }

    public static bool ContentChanged(AudioFingerprint previous, AudioFingerprint current)
    {
        // Непересекающиеся диапазоны не сравнимы. Сдвиг кодека уточняем в пределах 120 мс.
        var start = Math.Max(previous.StartMs, current.StartMs);
        var first = (int)Math.Round((start - previous.StartMs) * (FramesPerSecond / 1000d));
        var second = (int)Math.Round((start - current.StartMs) * (FramesPerSecond / 1000d));
        var count = Math.Min(previous.Frames.Length - first, current.Frames.Length - second);
        if (count < 2 * FramesPerSecond)
            return false;

        var a = previous.Frames[first..(first + count)];
        var b = current.Frames[second..(second + count)];
        if (a.Count(frame => frame != null) < FramesPerSecond && b.Count(frame => frame != null) < FramesPerSecond)
            return false;

        var comparison = SpectralComparison.Compare(a, b, 0);
        return comparison.OverlapSimilarity < 0.75 || comparison.StereoDistance > 0.15
            || comparison.EnvelopeDistance > 0.20 || comparison.LongestDifferenceMs >= 1500;
    }

    private static int FrameCount(int sampleCount) => sampleCount * FramesPerSecond / SampleRate - 1;

    private static void Validate(int startMs, int sampleCount, int count)
    {
        if (startMs is < 0 or > int.MaxValue - MaximumSeconds * 1000
            || sampleCount is < MinimumSeconds * SampleRate or > MaximumSeconds * SampleRate
            || count <= 0 || count > sampleCount / (4096 / 3))
            throw new InvalidDataException(FingerprintErrorMessages.InvalidBounds);
    }

    private static bool ValidChannel(ReadOnlySpan<float> samples)
    {
        foreach (var sample in samples)
        {
            if (!float.IsFinite(sample) || Math.Abs(sample) > 8)
                return false;
        }

        return true;
    }
}
