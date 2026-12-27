using static Musx.Infrastructure.Recognition.AudioChunker;

namespace Musx.Infrastructure.Recognition;

internal sealed class Mp3Frames
{
    internal const int HeaderSize = 4;
    private const int Id3HeaderSize = 10;
    private static readonly int[] SampleRates = [44_100, 48_000, 32_000];
    private static readonly int[] Mpeg1Rates = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
    private static readonly int[] Mpeg2Rates = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
    private long firstSample;
    private int rate;
    private int scanned;
    private int samples;
    private int boundary;
    private int boundarySamples;

    public void Reset()
    {
        firstSample = 0;
        rate = 0;
        scanned = 0;
        samples = 0;
        boundary = 0;
        boundarySamples = 0;
    }

    public int Extract(ReadOnlySpan<byte> bytes, bool flush, List<AudioChunk> chunks)
    {
        if (rate == 0 && bytes.StartsWith("ID3"u8))
            return TagLength(bytes);

        while (bytes.Length - scanned >= HeaderSize)
        {
            var frame = bytes[scanned..];
            if (frame.StartsWith("TAG"u8) && frame.Length == 128)
                break;

            var length = ReadHeader(frame, out var frameSamples);
            if (length <= 0)
                return -1;
            if (length > frame.Length)
                break;

            // Оставляем индекс для декодера. FFmpeg пропускает этот кадр и задержку кодека.
            if (firstSample == 0 && scanned == 0 && Mp3Index.TryRead(frame[..length], out var delay))
                frameSamples = -delay;

            scanned += length;
            samples += frameSamples;
            if (boundary == 0 && Milliseconds(samples) >= TargetMs)
            {
                boundary = scanned;
                boundarySamples = samples;
            }

            // Оставляем достаточно кадров для самостоятельного анализа последнего куска.
            if (boundary != 0 && Milliseconds(samples - boundarySamples) >= MinimumMs)
                return Emit(bytes, boundary, boundarySamples, chunks);
        }

        return flush && samples > 0 && Milliseconds(samples) >= MinimumMs
            ? Emit(bytes, scanned, samples, chunks)
            : 0;
    }

    private int Emit(ReadOnlySpan<byte> bytes, int length, int sampleCount, List<AudioChunk> chunks)
    {
        var start = Milliseconds(firstSample);
        if (start > int.MaxValue - TargetMs - MinimumMs)
            return -1;

        chunks.Add(new AudioChunk(bytes[..length].ToArray(), (int)start));
        firstSample += sampleCount;
        scanned -= length;
        samples -= sampleCount;
        boundary = 0;
        boundarySamples = 0;
        return length;
    }

    private long Milliseconds(long count) => count * 1000 / rate;

    private int ReadHeader(ReadOnlySpan<byte> frame, out int frameSamples)
    {
        frameSamples = 0;
        var version = (frame[1] >> 3) & 3;
        var bitrate = frame[2] >> 4;
        var frequency = (frame[2] >> 2) & 3;
        var padding = (frame[2] >> 1) & 1;
        if (frame[0] != 0xff || (frame[1] & 0xe6) != 0xe2 || version == 1 || bitrate is 0 or 15 || frequency == 3)
            return -1;

        var sampleRate = SampleRates[frequency] / (version == 3 ? 1 : version == 2 ? 2 : 4);
        if (rate != 0 && rate != sampleRate)
            return -1;

        rate = sampleRate;
        frameSamples = version == 3 ? 1152 : 576;
        var kbps = (version == 3 ? Mpeg1Rates : Mpeg2Rates)[bitrate];
        return frameSamples / 8 * 1000 * kbps / rate + padding;
    }

    private static int TagLength(ReadOnlySpan<byte> data)
    {
        if (data.Length < Id3HeaderSize)
            return 0;

        var size = 0;
        foreach (var b in data[6..Id3HeaderSize])
        {
            if (b >= 128)
                return -1;

            size = (size << 7) | b;
        }

        size += Id3HeaderSize;
        if (data[3] == 4 && (data[5] & 0x10) != 0)
            size += Id3HeaderSize;

        return size <= data.Length ? size : 0;
    }
}
