using static System.Buffers.Binary.BinaryPrimitives;

namespace Musx.Infrastructure.Recognition;

internal static class Mp3Index
{
    private const int VbriOffset = Mp3Frames.HeaderSize + 32;
    private const int VbriCounts = 10;
    private const int XingHeaderSize = 8;
    private const uint FrameCount = 1;
    private const uint StreamSize = 2;
    private const uint SeekTable = 4;
    private const uint Quality = 8;
    private const int SeekTableSize = 100;
    private const int EncoderDelayOffset = 21;
    private const int DecoderDelay = 529;

    public static bool TryRead(ReadOnlySpan<byte> frame, out int delay)
    {
        delay = 0;
        var mpeg1 = (frame[1] & 0x18) == 0x18;
        var mono = (frame[3] & 0xc0) == 0xc0;
        var sideInfo = (mpeg1, mono) switch
        {
            (true, false) => 32,
            (false, true) => 9,
            _ => 17
        };
        var offset = Mp3Frames.HeaderSize + sideInfo;
        if (frame.Length < offset + XingHeaderSize)
            return false;

        var tag = frame[offset..];
        if (!tag.StartsWith("Xing"u8) && !tag.StartsWith("Info"u8))
            return HasVbri(frame);

        var flags = ReadUInt32BigEndian(tag[4..]);
        var counts = ((flags & FrameCount) != 0 ? sizeof(uint) : 0)
            + ((flags & StreamSize) != 0 ? sizeof(uint) : 0);
        if (tag.Length < XingHeaderSize + counts || !tag.Slice(XingHeaderSize, counts).ContainsAnyExcept((byte)0))
            return false;

        var encoderOffset = XingHeaderSize + counts
            + ((flags & SeekTable) != 0 ? SeekTableSize : 0)
            + ((flags & Quality) != 0 ? sizeof(uint) : 0);
        if (tag.Length < encoderOffset + EncoderDelayOffset + 3)
            return true;

        var encoder = tag[encoderOffset..];
        if (encoder.StartsWith("LAME"u8) || encoder.StartsWith("Lavc"u8) || encoder.StartsWith("Lavf"u8))
        {
            // Два 12-битных поля содержат задержку в начале и дополнение в конце.
            delay = (ReadUInt16BigEndian(encoder[EncoderDelayOffset..]) >> 4) + DecoderDelay;
        }

        return true;
    }

    private static bool HasVbri(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < VbriOffset + VbriCounts + 2 * sizeof(uint))
            return false;

        var tag = frame[VbriOffset..];
        return tag.StartsWith("VBRI"u8) && ReadUInt16BigEndian(tag[4..]) == 1
            && ReadUInt64BigEndian(tag[VbriCounts..]) != 0;
    }
}
