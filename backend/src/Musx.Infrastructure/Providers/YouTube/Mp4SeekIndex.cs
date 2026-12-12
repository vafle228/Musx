using Musx.Infrastructure.Providers.YouTube.Mp4;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Musx.Infrastructure.Providers.YouTube;

// WebKit под Windows ищет mfra в конце файла. Без него при перемотке он запрашивает
// заголовки всех предыдущих фрагментов, даже когда в начале есть индекс sidx.
public static class Mp4SeekIndex
{
    private const int MaxPrefixSize = 64 * 1024;
    private const int BoxHeaderSize = 8;
    private const int TfraHeaderSize = 24;
    private const int MfroSize = 16;

    // В tfra версии 1 за временем и смещением идут номера traf, trun и sample по одному байту.
    private const int EntrySize = sizeof(ulong) + sizeof(long) + 3;

    public static byte[] Create(ReadOnlySpan<byte> prefix, long fileSize)
    {
        if (prefix.Length > fileSize)
            return [];

        prefix = prefix[..Math.Min(prefix.Length, MaxPrefixSize)];
        if (!SegmentIndex.TryRead(prefix, out var index))
            return [];

        var tfraSize = TfraHeaderSize + index.Count * EntrySize;
        var result = new byte[BoxHeaderSize + tfraSize + MfroSize];
        var tfra = result.AsSpan(BoxHeaderSize, tfraSize);

        WriteBoxHeader(result, "mfra"u8);
        WriteTrackHeader(tfra, index);

        if (!TryWriteEntries(tfra[TfraHeaderSize..], prefix, index, fileSize))
            return [];

        var footer = result.AsSpan(^MfroSize);
        WriteBoxHeader(footer, "mfro"u8);
        WriteInt32BigEndian(footer[^sizeof(int)..], result.Length);

        return result;
    }

    private static void WriteBoxHeader(Span<byte> box, ReadOnlySpan<byte> type)
    {
        WriteInt32BigEndian(box, box.Length);
        type.CopyTo(box[sizeof(int)..]);
    }

    private static void WriteTrackHeader(Span<byte> tfra, SegmentIndex index)
    {
        WriteBoxHeader(tfra, "tfra"u8);
        tfra[BoxHeaderSize] = 1;
        WriteUInt32BigEndian(tfra[12..], index.TrackId);
        WriteInt32BigEndian(tfra[20..], index.Count);
    }

    private static bool TryWriteEntries(
        Span<byte> entries,
        ReadOnlySpan<byte> prefix,
        SegmentIndex index,
        long fileSize)
    {
        var time = index.FirstTimestamp;
        var offset = index.FirstFragmentOffset;

        for (var i = 0; i < index.Count; i++)
        {
            var (length, duration) = index.GetReference(i);
            if (duration == 0 || time > ulong.MaxValue - duration)
                return false;

            if (!IsValidFragment(prefix, offset, length))
                return false;

            WriteEntry(entries.Slice(i * EntrySize, EntrySize), time, offset);
            time += duration;
            offset += length;
        }

        return offset == fileSize;
    }

    private static bool IsValidFragment(ReadOnlySpan<byte> prefix, long offset, int length)
    {
        // Вложенный sidx помечен старшим битом размера и читается как отрицательная длина.
        if (length < 2 * BoxHeaderSize)
            return false;

        // Только начало файла доступно без дополнительных запросов к CDN.
        if (offset > prefix.Length - BoxHeaderSize)
            return true;

        var fragment = prefix[(int)offset..];
        var moofSize = ReadInt32BigEndian(fragment);

        return fragment[4..8].SequenceEqual("moof"u8)
            && moofSize >= BoxHeaderSize
            && moofSize <= length - BoxHeaderSize;
    }

    private static void WriteEntry(Span<byte> entry, ulong time, long offset)
    {
        WriteUInt64BigEndian(entry, time);
        WriteInt64BigEndian(entry[sizeof(ulong)..], offset);
        entry[^3..].Fill(1);
    }
}
