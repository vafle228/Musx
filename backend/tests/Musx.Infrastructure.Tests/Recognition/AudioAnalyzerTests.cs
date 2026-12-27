using AwesomeAssertions;
using Musx.Core.Recognition;
using Musx.Infrastructure.Recognition;
using Musx.Infrastructure.Tests.Recognition.Fixtures;
using NUnit.Framework;

namespace Musx.Infrastructure.Tests.Recognition;

public class AudioAnalyzerTests
{
    [Test]
    public async Task AnalyzeAsync_RejectsUnexpectedContainer_BeforeStartingDecoder()
    {
        var analyzer = new AudioAnalyzer("unused", "unused");

        var analyze = () => analyzer.AnalyzeAsync(new byte[10], "file", 0, default);

        await analyze.Should().ThrowAsync<InvalidDataException>();
    }

    [Test]
    public async Task AnalyzeAsync_RejectsOversizedInput_BeforeStartingDecoder()
    {
        var analyzer = new AudioAnalyzer("unused", "unused");
        var data = new byte[AudioAnalyzer.MaxAudioBytes + 1];

        var analyze = () => analyzer.AnalyzeAsync(data, "audio/mp4", 0, default);

        await analyze.Should().ThrowAsync<InvalidDataException>();
    }

    [Test]
    public async Task AnalyzeAsync_PropagatesCancellation_BeforeStartingDecoder()
    {
        var analyzer = new AudioAnalyzer("unused", "unused");

        var analyze = () => analyzer.AnalyzeAsync(new byte[10], "mp3", 0, new CancellationToken(true));

        await analyze.Should().ThrowAsync<OperationCanceledException>();
    }

    [Test]
    public async Task AnalyzeAsync_DistinguishesMissingTool_FromCorruptMedia()
    {
        var analyzer = new AudioAnalyzer("musx-unavailable-decoder", "unused");

        var analyze = () => analyzer.AnalyzeAsync(new byte[10], "mp3", 0, default);

        await analyze.Should().ThrowAsync<IOException>();
    }

    [TestCase("mp3", 38, 2)]
    [TestCase("mp4", 12, 1)]
    public async Task AnalyzeAsync_DecodesSyntheticSignal_AcrossCompleteChunks(string format, int seconds, int expectedCount)
    {
        var analyzer = new AudioAnalyzer(EncodedProbe.Ffmpeg, EncodedProbe.Fpcalc);
        var audio = await EncodedProbe.CreateAsync(format, seconds);
        var chunker = new AudioChunker(format, audio.Length);
        var chunks = chunker.Append(0, audio);
        var fragments = new List<AudioFingerprint>();

        foreach (var chunk in chunks)
            fragments.Add(await analyzer.AnalyzeAsync(chunk.Audio, format, chunk.StartMs, default));

        fragments.Should().HaveCount(expectedCount);
        fragments[0].StartMs.Should().Be(0);
        fragments[^1].EndMs.Should().BeInRange(seconds * 1000 - 100, seconds * 1000 + 100);
        var profile = new RecordingProfile("A", "B", seconds * 1000, fragments);
        profile.CoveredMs.Should().Be(seconds * 1000);
        RecordingMatcher.Compare(profile, profile).Outcome.Should().Be(RecognitionOutcome.Copy);
    }

    [Test]
    public async Task AnalyzeAsync_DecodesIndexedFragment_AfterSkippingFirstMoof()
    {
        var analyzer = new AudioAnalyzer(EncodedProbe.Ffmpeg, EncodedProbe.Fpcalc);
        var encoded = await EncodedProbe.CreateAsync("mp4", 13);
        var (audio, second) = AudioFrames.WithTwoSegments(encoded);
        var reader = new AudioChunker("mp4", audio.Length);
        reader.Append(0, audio.AsSpan(0, 4096));
        var chunk = reader.Append(second, audio.AsSpan(second)).Single();

        var result = await analyzer.AnalyzeAsync(chunk.Audio, "mp4", chunk.StartMs, default);

        result.StartMs.Should().Be(5000);
        result.EndMs.Should().BeInRange(9900, 10_100);
    }

    [Test]
    public async Task AnalyzeAsync_DropsInvalidInput_WithRealDecoder()
    {
        var analyzer = new AudioAnalyzer(EncodedProbe.Ffmpeg, EncodedProbe.Fpcalc);

        var analyze = () => analyzer.AnalyzeAsync(new byte[1024], "mp3", 0, default);

        await analyze.Should().ThrowAsync<InvalidDataException>();
    }
}
