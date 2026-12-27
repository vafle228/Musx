using AwesomeAssertions;
using Musx.Core.Recognition;
using Musx.Core.Tests.Recognition.Fixtures;
using NUnit.Framework;

namespace Musx.Core.Tests.Recognition;

public class AudioFingerprintTests
{
    [Test]
    public void Decode_PreservesPositionKeysAndSpectrum_AfterRoundTrip()
    {
        var original = Probe.Analyze(startMs: 13_533);
        var stored = original.Encode();

        var restored = AudioFingerprint.Decode(stored);

        restored.StartMs.Should().Be(13_533);
        restored.EndMs.Should().Be(25_533);
        restored.Keys.Should().Equal(original.Keys);
        restored.Encode().Should().Equal(stored);
        AudioFingerprint.ContentChanged(original, restored).Should().BeFalse();
    }

    [TestCase(0)]
    [TestCase(11)]
    [TestCase(15)]
    public void Decode_RejectsCorruption_BeforeAllocatingArrays(int index)
    {
        var data = Probe.Analyze().Encode();
        data[index] = 255;

        var decode = () => AudioFingerprint.Decode(data);

        decode.Should().Throw<InvalidDataException>();
    }

    [Test]
    public void Decode_RequiresCompleteWindows_WhenFingerprintIsTruncated()
    {
        var bytes = Probe.Analyze().Encode();

        var decode = () => AudioFingerprint.Decode(bytes[..^1]);

        decode.Should().Throw<InvalidDataException>();
    }

    [Test]
    public void ContentChanged_DetectsNewSound_AtSamePosition()
    {
        var a = Probe.Analyze();
        var b = Probe.Analyze(seed: 11);

        var changed = AudioFingerprint.ContentChanged(a, b);

        changed.Should().BeTrue();
    }

    [Test]
    public void ContentChanged_IgnoresLevel_WhenRecordingIsQuieter()
    {
        var a = Probe.Analyze();
        var b = Probe.Analyze(gain: 0.5);

        var changed = AudioFingerprint.ContentChanged(a, b);

        changed.Should().BeFalse();
    }

    [Test]
    public void ContentChanged_IgnoresOtherSections_WhenIntervalsAreDisjoint()
    {
        var a = Probe.Analyze();
        var b = Probe.Analyze(seed: 11, startMs: a.EndMs);

        var changed = AudioFingerprint.ContentChanged(a, b);

        changed.Should().BeFalse();
    }

    [Test]
    public void Extract_RejectsSilence_EvenWithValuesFromChromaprint()
    {
        var silence = new float[AudioFingerprint.SampleRate * 4];

        var extract = () => AudioFingerprint.Extract(0, silence, silence, [1]);

        extract.Should().Throw<InvalidDataException>();
    }

    [Test]
    public void CoveredMs_CountsOverlapsOnce_WithoutFillingARealGap()
    {
        var start = Probe.Analyze();
        var middle = Probe.Analyze(startMs: 5000);
        var end = Probe.Analyze(startMs: 20_000);
        var profile = new RecordingProfile("A", "B", 30_000, [end, middle, start, start]);

        var covered = profile.CoveredMs;

        covered.Should().Be(27_000);
    }
}
