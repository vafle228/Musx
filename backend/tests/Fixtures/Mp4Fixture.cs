using static System.Buffers.Binary.BinaryPrimitives;

namespace Musx.Tests.Fixtures;

internal static class Mp4Fixture
{
    private const int TrackId = 7;
    private const int Timescale = 44_100;
    private const int FirstLength = 120_000;
    private const int SecondLength = 90_000;
    private const int FirstDuration = 441_000;
    private const int SecondDuration = 330_000;
    private const int IndexSize = 56;
    private const int WideExtraBytes = 8;
    private const ulong WideTimestamp = 1UL << 40;

    // Позиции полей в тестовом файле с sidx версии 0.
    public const int FileType = 0;
    public const int Movie = 16;
    public const int Index = Movie + 8;
    public const int Version = Index + 8;
    public const int FirstOffset = Index + 24;
    public const int ReferenceCount = Index + 30;
    public const int FirstReference = Index + 32;
    public const int FirstFragment = Index + IndexSize;
    public const int FragmentType = FirstFragment + 4;
    public const int Length = FirstFragment + FirstLength + SecondLength;

    public static int FileSize(bool wide) => wide ? Length + WideExtraBytes : Length;

    public static byte[] Prefix(bool wide = false, ulong timestamp = WideTimestamp)
    {
        var indexSize = wide ? IndexSize + WideExtraBytes : IndexSize;
        byte[] timing = wide ? [.. UInt64(timestamp), .. UInt64(0)] : [.. Int32(0), .. Int32(0)];

        return
        [
            .. Int32(16), .. "ftyp"u8, .. "M4A "u8, .. Int32(0),
            .. Int32(8), .. "moov"u8,

            .. Int32(indexSize), .. "sidx"u8,
            (byte)(wide ? 1 : 0), 0, 0, 0,
            .. Int32(TrackId), .. Int32(Timescale),
            .. timing, .. Int32(2),
            .. Reference(FirstLength, FirstDuration),
            .. Reference(SecondLength, SecondDuration),

            .. Int32(1816), .. "moof"u8
        ];
    }

    public static byte[] ExpectedSeekIndex(bool wide)
    {
        var start = wide ? WideTimestamp : 0;
        var offset = wide ? FirstFragment + WideExtraBytes : FirstFragment;

        return
        [
            .. Int32(86), .. "mfra"u8,
            .. Int32(62), .. "tfra"u8, 1, 0, 0, 0,
            .. Int32(TrackId), .. Int32(0), .. Int32(2),

            .. UInt64(start), .. UInt64((ulong)offset), 1, 1, 1,
            .. UInt64(start + FirstDuration), .. UInt64((ulong)offset + FirstLength), 1, 1, 1,

            .. Int32(16), .. "mfro"u8, .. Int32(0), .. Int32(86)
        ];
    }

    private static byte[] Reference(int length, int duration) => [.. Int32(length), .. Int32(duration), .. Int32(0)];

    private static byte[] Int32(int value)
    {
        var bytes = new byte[sizeof(int)];
        WriteInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] UInt64(ulong value)
    {
        var bytes = new byte[sizeof(ulong)];
        WriteUInt64BigEndian(bytes, value);
        return bytes;
    }
}
