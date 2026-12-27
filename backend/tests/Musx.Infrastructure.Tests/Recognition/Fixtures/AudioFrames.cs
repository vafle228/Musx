using Musx.Tests.Fixtures;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Musx.Infrastructure.Tests.Recognition.Fixtures;

internal static class AudioFrames
{
    public const int Mp3FrameSize = 417;
    public const int SecondOffset = Mp4Fixture.FirstFragment + 120_000;

    public static byte[] Mp3(int count)
    {
        var result = new byte[Mp3FrameSize * count];
        for (var i = 0; i < count; i++)
        {
            // MPEG-1 Layer III, 128 кбит/с при 44,1 кГц, 1152 отсчёта на кадр.
            WriteUInt32BigEndian(result.AsSpan(Mp3FrameSize * i), 0xfffb9000);
        }

        return result;
    }

    public static byte[] IndexedMp4()
    {
        var result = new byte[Mp4Fixture.Length];
        Mp4Fixture.Prefix().CopyTo(result, 0);
        WriteSegment(result.AsSpan(Mp4Fixture.FirstFragment..SecondOffset));
        WriteSegment(result.AsSpan(SecondOffset..));
        return result;
    }

    public static (byte[] Audio, int Offset) WithTwoSegments(byte[] encoded)
    {
        // Преобразуем первые два сгенерированных moof/mdat в поток с плоским индексом YouTube.
        var movie = ReadInt32BigEndian(encoded);
        var first = movie + ReadInt32BigEndian(encoded.AsSpan(movie));
        var second = SegmentEnd(encoded, first);
        var end = SegmentEnd(encoded, second);
        var index = Mp4Fixture.Prefix()[Mp4Fixture.Index..Mp4Fixture.FirstFragment];
        var reference = index.AsSpan(Mp4Fixture.FirstReference - Mp4Fixture.Index);
        WriteInt32BigEndian(reference, second - first);
        WriteInt32BigEndian(reference[4..], 5 * 44_100);
        WriteInt32BigEndian(reference[12..], end - second);
        WriteInt32BigEndian(reference[16..], 5 * 44_100);
        byte[] bytes = [.. encoded.AsSpan(0, first), .. index, .. encoded.AsSpan(first, end - first)];
        return (bytes, second + index.Length);
    }

    private static int SegmentEnd(byte[] data, int start)
    {
        var media = start + ReadInt32BigEndian(data.AsSpan(start));
        return media + ReadInt32BigEndian(data.AsSpan(media));
    }

    private static void WriteSegment(Span<byte> target)
    {
        const int MovieSize = 1816;
        WriteInt32BigEndian(target, MovieSize);
        "moof"u8.CopyTo(target[4..]);
        WriteInt32BigEndian(target[MovieSize..], target.Length - MovieSize);
        "mdat"u8.CopyTo(target[(MovieSize + 4)..]);
    }
}
