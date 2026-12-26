using AwesomeAssertions;
using Musx.RecordingPilot.Analysis;
using Musx.RecordingPilot.Signals;
using NUnit.Framework;

namespace Musx.RecordingPilot.Tests;

[TestFixture]
public sealed class EvidenceTests
{
    [TestCase("gain", true)]
    [TestCase("quantized", true)]
    [TestCase("spatial", false)]
    [TestCase("short-mute", false)]
    [TestCase("partial", false)]
    [TestCase("mashup", false)]
    [TestCase("quiet-layer", false)]
    [TestCase("remaster", false)]
    public void VerifiedCopy_ChecksBothSignals_EvenWhenFingerprintsCoincide(string variant, bool expected)
    {
        var a = Spectrum.Extract(Synthetic.Render(301, "original", 20));
        var b = Spectrum.Extract(Synthetic.Render(301, variant, 20));
        var identical = new FingerprintMatch(1, 0);

        var scores = new Evidence(true, true, identical, a.Compare(b, 0));

        scores.VerifiedCopy.Should().Be(expected);
    }

    [Test]
    public void Compare_RetrievesButDefersLongIntro_WhenCoverageOnOneSideIsTooLow()
    {
        var random = new Random(7);
        var source = Enumerable.Range(0, 140).Select(_ => (uint)random.NextInt64(1L << 32)).ToArray();
        uint[] video = [.. new uint[32], .. source];
        var a = new Profile(20000, source, Spectrum.Extract(Synthetic.Render(304, "original", 20)));
        var b = new Profile(24000, video, Spectrum.Extract(Synthetic.Render(304, "long-intro", 20)));

        var scores = Evidence.Compare(new Card("Artist", "Title", 20000), new Card("", "Edit", 24000), a, b);

        scores.Metadata.Should().BeFalse();
        scores.FingerprintCandidate.Should().BeFalse();
        scores.Candidate.Should().BeTrue();
        scores.Extended!.OffsetSeconds.Should().BeApproximately(4, 0.1);
        scores.VerifiedCopy.Should().BeFalse();
        scores.Outcome.Should().Be("conflict");
    }

    [Test]
    public void Compare_ReportsInsufficientEvidence_WhenOnlyCardMatches()
    {
        var card = new Card("Artist", "Title", 20000);
        var signal = Synthetic.Render(302, "original", 20);
        var profile = new Profile(20000, new uint[64], Spectrum.Extract(signal));

        var scores = Evidence.Compare(card, card, profile, null);

        scores.Baseline.Should().BeTrue();
        scores.VerifiedCopy.Should().BeFalse();
        scores.Outcome.Should().Be("insufficient");
    }

    [Test]
    public void Compare_RefinesOffsetSymmetrically_WhenClipStartsWithIntro()
    {
        var studio = Spectrum.Extract(Synthetic.Render(303, "original", 20));
        var clip = Spectrum.Extract(Synthetic.Render(303, "clip", 20));

        var forward = studio.Compare(clip, 0.99);
        var reverse = clip.Compare(studio, -0.99);

        forward.CoverageA.Should().BeGreaterThan(0.95);
        forward.CoverageB.Should().BeGreaterThan(0.90);
        reverse.Should().Be(forward with { CoverageA = forward.CoverageB, CoverageB = forward.CoverageA });
    }

    [Test]
    public void Compare_RejectsSilence_WhenBothTracksAreEmptyOfSound()
    {
        var silence = new float[Signal.Rate * 4];
        var spectrum = Spectrum.Extract(new Signal(silence, silence));

        var comparison = spectrum.Compare(spectrum, 0);

        comparison.CoverageA.Should().Be(0);
        comparison.CoverageB.Should().Be(0);
    }
}
