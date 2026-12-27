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

    [TestCase(0xfffb9000u, 417, 36, 44_100, 1152)]
    [TestCase(0xfffb90c0u, 417, 21, 44_100, 1152)]
    [TestCase(0xfff38000u, 208, 21, 22_050, 576)]
    [TestCase(0xfff380c0u, 208, 13, 22_050, 576)]
    [TestCase(0xffe380c0u, 417, 13, 11_025, 576)]
    public void Append_SkipsIndexInTimeline_WhenFirstFrameArrivesInParts(uint header, int frameSize,
        int indexOffset, int rate, int samples)
    {
        const int Count = 1250;
        var frames = AudioFrames.Mp3(Count, frameSize, header);
        AudioFrames.WriteXingCount(frames.AsSpan(indexOffset), Count - 1);
        var reader = new AudioChunker("mp3", frames.Length);
        var split = indexOffset + 2;
        reader.Append(0, frames.AsSpan(..split));

        var chunks = reader.Append(split, frames.AsSpan(split));

        var audioFrames = chunks[0].Audio.Length / frameSize - 1;
        chunks[1].StartMs.Should().Be(audioFrames * samples * 1000 / rate);
    }

    [TestCase(21, 1249)]
    [TestCase(AudioFrames.Mp3FrameSize + 36, 1249)]
    [TestCase(36, 0)]
    public void Append_CountsEveryFrame_WhenXingIsMisplacedOrEmpty(int offset, int count)
    {
        var frames = AudioFrames.Mp3(1250);
        AudioFrames.WriteXingCount(frames.AsSpan(offset), count);
        var reader = new AudioChunker("mp3", frames.Length);

        var chunks = reader.Append(0, frames);

        var frameCount = chunks[0].Audio.Length / AudioFrames.Mp3FrameSize;
        chunks[1].StartMs.Should().Be(frameCount * 1152 * 1000 / 44_100);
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
    public void Flush_KeepsOriginalDeadline_WhenPreviousWriteContributesToTail()
    {
        const int FrameSize = 384;
        var frames = AudioFrames.Mp3(5000, FrameSize, 0xfffb9400);
        var reader = new AudioChunker("audio/mpeg", frames.Length);
        var first = DateTimeOffset.UnixEpoch;
        var split = 1208 * FrameSize;
        reader.Append(0, frames.AsSpan(..split), first);

        var head = reader.Append(split, frames.AsSpan(split, FrameSize), first.AddSeconds(2));
        var pending = reader.BufferedSince;
        var tail = reader.Flush();

        head.Single().Received.Should().Be(first);
        pending.Should().Be(first);
        tail.Single().Audio.Should().HaveCount(167 * FrameSize);
        tail.Single().Received.Should().Be(first);
        reader.BufferedSince.Should().BeNull();
    }

    [Test]
    public void Append_AdvancesDeadline_WhenOnlyNewBytesRemain()
    {
        var frames = AudioFrames.Mp3(5000, 384, 0xfffb9400);
        var reader = new AudioChunker("audio/mpeg", frames.Length);
        var first = DateTimeOffset.UnixEpoch;
        var second = first.AddSeconds(30);
        reader.Append(0, frames.AsSpan(..180_000), first);

        var chunks = reader.Append(180_000, frames.AsSpan(180_000, 720_000), second);

        chunks.Select(chunk => chunk.Received).Should().Equal(first, second);
        reader.BufferedSince.Should().Be(second);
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
        var first = DateTimeOffset.UnixEpoch;
        reader.Append(0, file.AsSpan(..1024), first);
        var offset = AudioFrames.SecondOffset - 87;

        var chunks = reader.Append(offset, file.AsSpan(offset), first.AddSeconds(10));

        chunks.Should().ContainSingle();
        chunks[0].Received.Should().Be(first.AddSeconds(10));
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
