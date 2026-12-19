using AwesomeAssertions;
using Musx.Core.Playback;
using NUnit.Framework;

namespace Musx.Core.Tests.Playback;

[TestFixture]
public sealed class PreviewWindowTests
{
    [TestCase(7.25, 0, 7.25)]
    [TestCase(15, 0, 15)]
    [TestCase(16, 0.5, 15)]
    [TestCase(25, 5, 15)]
    [TestCase(44, 14.5, 15)]
    [TestCase(45, 30, 15)]
    [TestCase(600, 30, 15)]
    [TestCase(601, 60.1, 15)]
    [TestCase(3600, 360, 15)]
    public void ForTrack_SelectsThePreview_ByRecordingDuration(double seconds, double start, double duration)
    {
        var preview = PreviewWindow.ForTrack(TimeSpan.FromSeconds(seconds));

        preview.StartSeconds.Should().Be(start);
        preview.DurationSeconds.Should().Be(duration);
    }
}
