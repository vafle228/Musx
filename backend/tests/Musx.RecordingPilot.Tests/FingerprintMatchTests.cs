using AwesomeAssertions;
using Musx.RecordingPilot.Analysis;
using NUnit.Framework;

namespace Musx.RecordingPilot.Tests;

[TestFixture]
public sealed class FingerprintMatchTests
{
    [Test]
    public void Compare_FindsOffsetInBothDirections_WhenIntroPrecedesSignal()
    {
        var source = Enumerable.Range(1, 80).Select(i => (uint)i).ToArray();
        uint[] video = [0, 0, 0, 0, 0, 0, 0, 0, .. source];

        var forward = FingerprintMatch.Compare(source, video);
        var backward = FingerprintMatch.Compare(video, source);

        forward!.Similarity.Should().Be(1);
        forward.OffsetSeconds.Should().BeApproximately(1, 0.02);
        backward!.OffsetSeconds.Should().Be(-forward.OffsetSeconds);
    }

    [Test]
    public void Compare_Abstains_WhenOverlapIsTooShort()
    {
        var samples = new uint[31];

        var match = FingerprintMatch.Compare(samples, samples);

        match.Should().BeNull();
    }
}
