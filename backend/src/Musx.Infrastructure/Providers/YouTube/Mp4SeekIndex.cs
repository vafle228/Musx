using static System.Buffers.Binary.BinaryPrimitives;

namespace Musx.Infrastructure.Providers.YouTube;

// WebKit под Windows ищет mfra в конце файла. Без него при перемотке он запрашивает
// заголовки всех предыдущих фрагментов, даже когда в начале есть индекс sidx.
public static class Mp4SeekIndex
{
    public static byte[] Create(ReadOnlySpan<byte> prefix, long fileSize)
    {
        if (prefix.Length > fileSize) return [];
        prefix = prefix[..Math.Min(prefix.Length, 65536)];
        var ftyp = BoxSize(prefix, "ftyp"u8);
        if (ftyp < 16) return [];
        var moov = BoxSize(prefix[ftyp..], "moov"u8);
        if (moov == 0) return [];
        var index = prefix[(ftyp + moov)..];
        var size = BoxSize(index, "sidx"u8);
        if (size < 32 || index[8] > 1) return [];

        // Только один плоский индекс YouTube, за которым сразу идут moof + mdat.
        var wide = index[8] == 1;
        var header = wide ? 40 : 32;
        if (size < header || ReadUInt32BigEndian(index[12..]) == 0 || ReadUInt32BigEndian(index[16..]) == 0)
            return [];
        var time = wide ? ReadUInt64BigEndian(index[20..]) : ReadUInt32BigEndian(index[20..]);
        var firstOffset = wide ? ReadUInt64BigEndian(index[28..]) : ReadUInt32BigEndian(index[24..]);
        var count = ReadUInt16BigEndian(index[(header - 2)..]);
        if (firstOffset != 0 || count == 0 || size != header + count * 12) return [];
        long offset = ftyp + moov + size;
        if (offset > prefix.Length - 8) return [];

        // tfra v1: время и смещение по 8 байт, номера traf, trun и sample по одному байту.
        var result = new byte[8 + 24 + count * 19 + 16];
        var tail = result.AsSpan();
        WriteInt32BigEndian(tail, tail.Length);
        "mfra"u8.CopyTo(tail[4..]);
        WriteInt32BigEndian(tail[8..], tail.Length - 24);
        "tfra"u8.CopyTo(tail[12..]);
        tail[16] = 1;
        index[12..16].CopyTo(tail[20..]);
        WriteInt32BigEndian(tail[28..], count);
        for (var i = 0; i < count; i++)
        {
            var reference = index[(header + i * 12)..];
            // Старший бит размера означает ссылку на вложенный sidx.
            var length = ReadInt32BigEndian(reference);
            var duration = ReadUInt32BigEndian(reference[4..]);
            if (length < 16 || duration == 0 || time > ulong.MaxValue - duration) return [];
            if (offset <= prefix.Length - 8)
            {
                var fragment = prefix[(int)offset..];
                var moof = ReadInt32BigEndian(fragment);
                if (!fragment[4..8].SequenceEqual("moof"u8) || moof < 8 || moof > length - 8) return [];
            }
            var entry = tail[(32 + i * 19)..];
            WriteUInt64BigEndian(entry, time);
            WriteInt64BigEndian(entry[8..], offset);
            entry[16] = entry[17] = entry[18] = 1;
            time += duration;
            offset += length;
        }
        if (offset != fileSize) return [];
        WriteInt32BigEndian(tail[^16..], 16);
        "mfro"u8.CopyTo(tail[^12..]);
        WriteInt32BigEndian(tail[^4..], tail.Length);
        return result;
    }

    private static int BoxSize(ReadOnlySpan<byte> data, ReadOnlySpan<byte> type)
    {
        if (data.Length < 8 || !data[4..8].SequenceEqual(type)) return 0;
        var size = ReadInt32BigEndian(data);
        return size >= 8 && size <= data.Length ? size : 0;
    }
}
