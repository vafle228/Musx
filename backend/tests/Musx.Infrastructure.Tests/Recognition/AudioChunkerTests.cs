using AwesomeAssertions;
using Musx.Infrastructure.Recognition;
using Musx.Infrastructure.Tests.Recognition.Fixtures;
using Musx.Tests.Fixtures;
using NUnit.Framework;

namespace Musx.Infrastructure.Tests.Recognition;

public class AudioChunkerTests
{
    [Test]
    public void Append_EmitsCompleteFramesWithAbsolutePosition_AcrossWritesAndTags()
    {
        var frames = AudioFrames.Mp3(1250);
        byte[] audio = [.. "ID3"u8, 4, 0, 0, 0, 0, 0, 3, 9, 8, 7, .. frames];
        var reader = new AudioChunker("audio/mpeg", audio.Length);
        var chunks = new List<AudioChunk>();

        for (var i = 0; i < audio.Length; i += 1021)
            chunks.AddRange(reader.Append(i, audio.AsSpan(i, Math.Min(1021, audio.Length - i))));

        chunks.Should().HaveCount(2);
        chunks[0].StartMs.Should().Be(0);
        (chunks[0].Audio.Length % AudioFrames.Mp3FrameSize).Should().Be(0);
        var frameCount = chunks[0].Audio.Length / AudioFrames.Mp3FrameSize;
        chunks[1].StartMs.Should().Be(frameCount * 1152 * 1000 / 44_100);
        chunks.SelectMany(c => c.Audio).Should().Equal(frames);
        reader.BufferedBytes.Should().Be(0);
    }

    [Test]
    public void Flush_EmitsOnlyCompleteMp3Frames_WhenRequestStopsMidFrame()
    {
        var frames = AudioFrames.Mp3(500);
        var reader = new AudioChunker("mp3", frames.Length);
        reader.Append(0, frames.AsSpan(..^15));

        var chunks = reader.Flush();

        chunks.Should().ContainSingle();
        chunks[0].Audio.Should().Equal(frames[..^AudioFrames.Mp3FrameSize]);
        reader.Flush().Should().BeEmpty();
    }

    [Test]
    public void Append_IgnoresDuplicateIntervals_AndPreservesConsecutiveMp3()
    {
        var frames = AudioFrames.Mp3(500);
        var reader = new AudioChunker("mp3", frames.Length);
        reader.Append(0, frames.AsSpan(..80_000));

        reader.Append(10_000, frames.AsSpan(10_000, 50_000));
        var chunks = reader.Append(70_000, frames.AsSpan(70_000));

        chunks.Single().Audio.Should().Equal(frames);
    }

    [Test]
    public void Append_NeverBridgesGap_InVariableBitrateMp3()
    {
        var frames = AudioFrames.Mp3(500);
        var reader = new AudioChunker("mp3", frames.Length);
        reader.Append(0, frames.AsSpan(..30_000));

        var chunks = reader.Append(60_000, frames.AsSpan(60_000));

        chunks.Should().BeEmpty();
        reader.Flush().Should().BeEmpty();
    }

    [Test]
    public void Append_UsesMovieAndCorrectTime_AfterSeekingPastFirstSegment()
    {
        var file = AudioFrames.IndexedMp4();
        var reader = new AudioChunker("audio/mp4", file.Length);
        reader.Append(0, file.AsSpan(..1024));
        var offset = AudioFrames.SecondOffset - 87;

        var chunks = reader.Append(offset, file.AsSpan(offset));

        chunks.Should().ContainSingle();
        chunks[0].StartMs.Should().Be(10_000);
        chunks[0].Audio[..Mp4Fixture.Index].Should().Equal(file[..Mp4Fixture.Index]);
        chunks[0].Audio[Mp4Fixture.Index..].Should().Equal(file[AudioFrames.SecondOffset..]);
    }

    [Test]
    public void Flush_IgnoresIndexesAndPartialSegments_WhenOnlyPrefixWasRead()
    {
        var file = AudioFrames.IndexedMp4();
        var reader = new AudioChunker("mp4", file.Length);
        reader.Append(0, file.AsSpan(..1024));

        var chunks = reader.Flush();

        chunks.Should().BeEmpty();
    }

    [Test]
    public void Append_DropsInvalidMediaBox_WhenSegmentIsCorrupt()
    {
        var file = AudioFrames.IndexedMp4();
        file[AudioFrames.SecondOffset + 1816 + 4] = 0;
        var reader = new AudioChunker("mp4", file.Length);

        var chunks = reader.Append(0, file);

        chunks.Should().BeEmpty();
    }

    [Test]
    public void Append_BoundsMemory_WhenNoUsableIndexOrFramesArrive()
    {
        var bytes = new byte[AudioChunker.MaxBufferedBytes + 1];
        var reader = new AudioChunker("mp4", bytes.Length);

        var chunks = reader.Append(0, bytes);

        chunks.Should().BeEmpty();
        reader.BufferedBytes.Should().BeLessThanOrEqualTo(AudioChunker.MaxBufferedBytes);
    }
}
