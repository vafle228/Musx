using Musx.Infrastructure.Providers.YouTube;
using NUnit.Framework;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Musx.Api.IntegrationTests;

public class Mp4SeekIndexTests
{
    private const int IndexStart = 24;
    private const int First = IndexStart + 32 + 2 * 12;
    internal const int Length = First + 120000 + 90000;

    internal static byte[] Prefix(bool wide = false)
    {
        var header = wide ? 40 : 32;
        var data = new byte[IndexStart + header + 24 + 8];
        WriteInt32BigEndian(data, 16);
        "ftyp"u8.CopyTo(data.AsSpan(4));
        WriteInt32BigEndian(data.AsSpan(16), 8);
        "moov"u8.CopyTo(data.AsSpan(20));
        var index = data.AsSpan(IndexStart);
        WriteInt32BigEndian(index, header + 24);
        "sidx"u8.CopyTo(index[4..]);
        index[8] = wide ? (byte)1 : (byte)0;
        WriteInt32BigEndian(index[12..], 7);
        WriteInt32BigEndian(index[16..], 44100);
        if (wide) WriteInt64BigEndian(index[20..], 1L << 40);
        index[header - 1] = 2;
        var entries = index[header..];
        WriteInt32BigEndian(entries, 120000);
        WriteInt32BigEndian(entries[4..], 441000);
        WriteInt32BigEndian(entries[12..], 90000);
        WriteInt32BigEndian(entries[16..], 330000);
        WriteInt32BigEndian(entries[24..], 1816);
        "moof"u8.CopyTo(entries[28..]);
        return data;
    }

    [TestCase(false)]
    [TestCase(true)]
    public void BuildsRandomAccessEntriesInOriginalTimeUnits(bool wide)
    {
        var start = wide ? 1L << 40 : 0;
        var offset = First + (wide ? 8 : 0);
        var tail = Mp4SeekIndex.Create(Prefix(wide), Length + (wide ? 8 : 0)).AsSpan();
        Assert.That(tail.Length, Is.EqualTo(86));
        Assert.That(ReadInt32BigEndian(tail), Is.EqualTo(tail.Length));
        Assert.That(tail[4..8].SequenceEqual("mfra"u8));
        Assert.That(ReadInt32BigEndian(tail[8..]), Is.EqualTo(62));
        Assert.That(tail[12..16].SequenceEqual("tfra"u8));
        Assert.That(tail[16], Is.EqualTo(1));
        Assert.That(ReadInt32BigEndian(tail[20..]), Is.EqualTo(7));
        Assert.That(ReadInt32BigEndian(tail[28..]), Is.EqualTo(2));
        Assert.That(ReadInt64BigEndian(tail[32..]), Is.EqualTo(start));
        Assert.That(ReadInt64BigEndian(tail[40..]), Is.EqualTo(offset));
        Assert.That(tail[48..51].ToArray(), Is.EqualTo(new byte[] { 1, 1, 1 }));
        Assert.That(ReadInt64BigEndian(tail[51..]), Is.EqualTo(start + 441000));
        Assert.That(ReadInt64BigEndian(tail[59..]), Is.EqualTo(offset + 120000));
        Assert.That(tail[^12..^8].SequenceEqual("mfro"u8));
        Assert.That(ReadInt32BigEndian(tail[^4..]), Is.EqualTo(tail.Length));
    }

    [Test]
    public void RejectsIncompleteOrInconsistentIndexes()
    {
        var data = Prefix();
        for (var i = 0; i < data.Length; i++)
            Assert.That(Mp4SeekIndex.Create(data.AsSpan(0, i), Length), Is.Empty);
        Assert.That(Mp4SeekIndex.Create(data, Length - 1), Is.Empty);
        Assert.That(Mp4SeekIndex.Create(data, Length + 1), Is.Empty);

        // Размеры блоков, версия, смещение, число записей, вложенный индекс и имя moof.
        foreach (var i in new[] { 0, 16, IndexStart, IndexStart + 8, IndexStart + 27, IndexStart + 31,
                     IndexStart + 32, First + 4 })
        {
            var broken = Prefix();
            broken[i] = 255;
            Assert.That(Mp4SeekIndex.Create(broken, Length), Is.Empty);
        }
        var wide = Prefix(true);
        WriteUInt64BigEndian(wide.AsSpan(IndexStart + 20), ulong.MaxValue);
        Assert.That(Mp4SeekIndex.Create(wide, Length + 8), Is.Empty);
    }
}
