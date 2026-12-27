using static System.Buffers.Binary.BinaryPrimitives;

namespace Musx.Infrastructure.Providers.YouTube.Mp4;

internal readonly ref struct SegmentIndex
{
    private const int BoxHeaderSize = 8;
    private const int HeaderSizeV0 = 32;
    private const int HeaderSizeV1 = 40;
    private const int ReferenceSize = 12;

    private readonly ReadOnlySpan<byte> references;

    private SegmentIndex(uint trackId, uint timescale, ulong firstTimestamp, long firstFragmentOffset, ReadOnlySpan<byte> references)
    {
        TrackId = trackId;
        Timescale = timescale;
        FirstTimestamp = firstTimestamp;
        FirstFragmentOffset = firstFragmentOffset;
        this.references = references;
    }

    public uint TrackId { get; }
    public uint Timescale { get; }
    public ulong FirstTimestamp { get; }
    public long FirstFragmentOffset { get; }
    public int Count => references.Length / ReferenceSize;

    public (int Length, uint Duration) GetReference(int index)
    {
        var reference = references.Slice(index * ReferenceSize, ReferenceSize);
        return (ReadInt32BigEndian(reference), ReadUInt32BigEndian(reference[sizeof(int)..]));
    }

    public static bool TryRead(ReadOnlySpan<byte> prefix, out SegmentIndex index)
    {
        index = default;

        var fileType = ReadBox(prefix, "ftyp"u8);
        if (fileType.Length < 16)
            return false;

        var movie = ReadBox(prefix[fileType.Length..], "moov"u8);
        if (movie.IsEmpty)
            return false;

        var indexOffset = fileType.Length + movie.Length;
        var sidx = ReadBox(prefix[indexOffset..], "sidx"u8);
        if (sidx.Length < HeaderSizeV0 || sidx[BoxHeaderSize] > 1)
            return false;

        var wide = sidx[BoxHeaderSize] == 1;
        var headerSize = wide ? HeaderSizeV1 : HeaderSizeV0;
        if (sidx.Length < headerSize)
            return false;

        var trackId = ReadUInt32BigEndian(sidx[12..]);
        var timescale = ReadUInt32BigEndian(sidx[16..]);
        if (trackId == 0 || timescale == 0)
            return false;

        var count = ReadUInt16BigEndian(sidx[(headerSize - sizeof(ushort))..]);
        if (count == 0 || sidx.Length != headerSize + count * ReferenceSize)
            return false;

        // Поддерживаем один плоский sidx, сразу за которым идёт первый moof.
        var firstOffset = wide ? ReadUInt64BigEndian(sidx[28..]) : ReadUInt32BigEndian(sidx[24..]);
        var firstFragment = indexOffset + sidx.Length;
        if (firstOffset != 0 || firstFragment > prefix.Length - BoxHeaderSize)
            return false;

        var firstTimestamp = wide ? ReadUInt64BigEndian(sidx[20..]) : ReadUInt32BigEndian(sidx[20..]);
        index = new SegmentIndex(trackId, timescale, firstTimestamp, firstFragment, sidx[headerSize..]);
        return true;
    }

    private static ReadOnlySpan<byte> ReadBox(ReadOnlySpan<byte> data, ReadOnlySpan<byte> type)
    {
        if (data.Length < BoxHeaderSize || !data[4..8].SequenceEqual(type))
            return [];

        var size = ReadInt32BigEndian(data);
        return size >= BoxHeaderSize && size <= data.Length ? data[..size] : [];
    }
}
