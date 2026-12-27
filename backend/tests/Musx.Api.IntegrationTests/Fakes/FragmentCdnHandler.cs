using System.Net;
using System.Net.Http.Headers;
using Musx.Tests.Fixtures;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Musx.Api.IntegrationTests.Fakes;

// Для проверки транспорта важны границы контейнеров. Декодирование проверяется на сигналах отдельно.
internal sealed class FragmentCdnHandler : HttpMessageHandler
{
    private const int FirstSegmentLength = 120_000;
    private const int Mp3FrameBytes = 384;
    private const int BoxHeader = 8;
    private static readonly byte[] Song = CreateSong();
    private static readonly byte[] Frames = CreateFrames();

    private readonly FakeCdnHandler settings;

    public FragmentCdnHandler(FakeCdnHandler settings)
    {
        this.settings = settings;
    }

    public int Requests { get; private set; }
    public byte[] Mix { get; } = CreateMix();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Requests++;
        var data = request.RequestUri!.Host.EndsWith(".yandex.net", StringComparison.Ordinal)
            ? Frames : settings.LongMix ? Mix : Song;
        var range = request.Headers.Range!.Ranges.Single();
        var start = (int)range.From!.Value;
        var end = (int)range.To!.Value;
        var body = new ByteArrayContent(data, start, end - start + 1);
        body.Headers.ContentRange = new ContentRangeHeaderValue(start, end, data.Length);

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = body });
    }

    private static byte[] CreateSong()
    {
        var song = new byte[FakeCdnHandler.SongSize];
        WriteInt32BigEndian(song, BoxHeader);
        "moov"u8.CopyTo(song.AsSpan(4));
        WriteInt32BigEndian(song.AsSpan(BoxHeader), song.Length - BoxHeader);
        "mdat"u8.CopyTo(song.AsSpan(BoxHeader + 4));

        return song;
    }

    private static byte[] CreateMix()
    {
        var mix = new byte[Mp4Fixture.Length];
        Mp4Fixture.Prefix().CopyTo(mix, 0);
        var segments = mix.AsSpan(Mp4Fixture.FirstFragment);
        FillSegment(segments[..FirstSegmentLength]);
        FillSegment(segments[FirstSegmentLength..]);

        return mix;
    }

    private static void FillSegment(Span<byte> segment)
    {
        WriteInt32BigEndian(segment, BoxHeader);
        "moof"u8.CopyTo(segment[4..]);
        WriteInt32BigEndian(segment[BoxHeader..], segment.Length - BoxHeader);
        "mdat"u8.CopyTo(segment[(BoxHeader + 4)..]);
        segment[(2 * BoxHeader)..].Fill(0x51);
    }

    private static byte[] CreateFrames()
    {
        var bytes = new byte[FakeCdnHandler.SongSize];
        // MPEG-1 Layer III, 128 кбит/с, 48 кГц, по 1152 отсчёта в кадре.
        for (var offset = 0; offset + Mp3FrameBytes <= bytes.Length; offset += Mp3FrameBytes)
            WriteUInt32BigEndian(bytes.AsSpan(offset), 0xfffb9400);

        return bytes;
    }
}
