using Musx.Infrastructure.Providers.YouTube.Mp4;
using static Musx.Infrastructure.Recognition.AudioChunker;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Musx.Infrastructure.Recognition;

internal sealed class Mp4Segments
{
    private const int HeaderSize = 8;
    private readonly long[] offsets;
    private readonly int[] times;
    public byte[] Init { get; }
    public int FirstOffset => (int)offsets[0];

    private Mp4Segments(byte[] init, long[] offsets, int[] times)
    {
        Init = init;
        this.offsets = offsets;
        this.times = times;
    }

    public static Mp4Segments? ReadIndex(ReadOnlySpan<byte> data, long sizeBytes)
    {
        if (!SegmentIndex.TryRead(data, out var index))
            return null;

        var offsets = new long[index.Count + 1];
        var times = new int[index.Count + 1];
        offsets[0] = index.FirstFragmentOffset;
        var ticks = 0L;
        for (var i = 0; i < index.Count; i++)
        {
            var (length, duration) = index.GetReference(i);
            if (length <= 2 * HeaderSize || duration == 0)
                return null;

            ticks += duration;
            var ms = ticks * 1000 / index.Timescale;
            offsets[i + 1] = offsets[i] + length;
            if (ms > int.MaxValue || ms <= times[i] || offsets[i + 1] > sizeBytes)
                return null;

            times[i + 1] = (int)ms;
        }

        // Для декодирования с середины нужен ftyp + moov без исходной таблицы смещений sidx.
        var movie = ReadInt32BigEndian(data);
        var initLength = movie + ReadInt32BigEndian(data[movie..]);
        return new Mp4Segments(data[..initLength].ToArray(), offsets, times);
    }

    public int Extract(ReadOnlySpan<byte> bytes, long position, bool flush, List<AudioChunk> chunks)
    {
        var first = Array.BinarySearch(offsets, position);
        if (first < 0)
        {
            var next = ~first;
            return next == offsets.Length ? bytes.Length : (int)Math.Min(bytes.Length, offsets[next] - position);
        }

        if (first == offsets.Length - 1)
            return bytes.Length;

        var end = first;
        while (end + 1 < offsets.Length && offsets[end + 1] - position <= bytes.Length)
        {
            var segment = bytes[(int)(offsets[end] - position)..(int)(offsets[end + 1] - position)];
            if (!IsCompleteFragment(segment))
                return -1;

            end++;
            if (times[end] - times[first] >= TargetMs && times[^1] - times[end] >= MinimumMs)
                break;
        }

        var duration = times[end] - times[first];
        var waitForTail = end != offsets.Length - 1 && times[^1] - times[end] < MinimumMs;
        if (duration < MinimumMs || !flush && end != offsets.Length - 1 && (duration < TargetMs || waitForTail))
            return 0;

        var length = (int)(offsets[end] - position);
        chunks.Add(new AudioChunk([.. Init, .. bytes[..length]], times[first]));
        return length;
    }

    private static bool IsCompleteFragment(ReadOnlySpan<byte> bytes)
    {
        var movie = ReadInt32BigEndian(bytes);
        if (movie < HeaderSize || movie >= bytes.Length - HeaderSize || !bytes[4..8].SequenceEqual("moof"u8))
            return false;

        var media = bytes[movie..];
        return media[4..8].SequenceEqual("mdat"u8) && ReadInt32BigEndian(media) == media.Length;
    }

    internal static bool HasAudio(ReadOnlySpan<byte> data)
    {
        var media = false;
        var movie = false;
        while (data.Length >= HeaderSize)
        {
            var length = ReadInt32BigEndian(data);
            if (length < HeaderSize || length > data.Length)
                return false;

            media |= length > HeaderSize && data[4..8].SequenceEqual("mdat"u8);
            movie |= data[4..8].SequenceEqual("moov"u8);
            data = data[length..];
        }

        return media && movie && data.IsEmpty;
    }
}
