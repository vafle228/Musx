using System.Text;
using Musx.Tests.Fixtures;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Musx.Infrastructure.Tests.Recognition.Fixtures;

internal static class AudioFrames
{
    public const int Mp3FrameSize = 417;
    public const int SecondOffset = Mp4Fixture.FirstFragment + 120_000;

    // По умолчанию MPEG-1 Layer III, 128 кбит/с при 44,1 кГц, 1152 отсчёта на кадр.
    public static byte[] Mp3(int count, int frameSize = Mp3FrameSize, uint header = 0xfffb9000)
    {
        var result = new byte[frameSize * count];
        for (var i = 0; i < count; i++)
            WriteUInt32BigEndian(result.AsSpan(frameSize * i), header);

        return result;
    }

    public static void WriteXingCount(Span<byte> tag, int frames)
    {
        "Xing"u8.CopyTo(tag);
        WriteInt32BigEndian(tag[4..], 1);
        WriteInt32BigEndian(tag[8..], frames);
    }

    public static byte[] Mp3WithIndex(byte[] audio, string index, int seconds, string? encoder)
    {
        const int Id3SizeOffset = 6;
        const int Id3HeaderSize = 10;
        const int FrameIndexOffset = 36;
        const int EncoderDelay = 576;
        const int SamplesPerFrame = 1152;
        const int Rate = 44_100;
        var prefix = 0;
        if (audio.AsSpan().StartsWith("ID3"u8))
        {
            foreach (var b in audio.AsSpan(Id3SizeOffset, Id3HeaderSize - Id3SizeOffset))
                prefix = (prefix << 7) | b;

            prefix += Id3HeaderSize;
        }

        var frame = Mp3(1);
        var frameCount = (seconds * Rate + EncoderDelay * 2) / SamplesPerFrame + 1;
        var streamSize = audio.Length - prefix + frame.Length;
        var tag = frame.AsSpan(FrameIndexOffset);
        Encoding.ASCII.GetBytes(index, tag);
        if (index == "VBRI")
        {
            WriteUInt16BigEndian(tag[4..], 1);
            WriteInt32BigEndian(tag[10..], streamSize);
            WriteInt32BigEndian(tag[14..], frameCount);
        }
        else
        {
            // Оба счётчика, опционально таблица переходов и поле качества перед LAME.
            var full = encoder != null && index == "Xing";
            WriteInt32BigEndian(tag[4..], full ? 15 : 3);
            WriteInt32BigEndian(tag[8..], frameCount);
            WriteInt32BigEndian(tag[12..], streamSize);
            if (encoder != null)
            {
                var extension = tag[(full ? 120 : 16)..];
                Encoding.ASCII.GetBytes(encoder, extension);
                var endPadding = frameCount * SamplesPerFrame - seconds * Rate - EncoderDelay;
                WriteInt32BigEndian(extension[20..], (EncoderDelay << 12) | endPadding);
            }
        }

        return [.. audio.AsSpan(0, prefix), .. frame, .. audio.AsSpan(prefix)];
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
