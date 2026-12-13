using AwesomeAssertions;
using Musx.Core.Playback;
using NUnit.Framework;

namespace Musx.Core.Tests.Playback;

[TestFixture]
public sealed class RecordingTests
{
    [TestCase("Луна — Свет (Official Audio)", 178_000, true)]
    [TestCase("свет [Audio]", 182_000, true)]
    [TestCase("Свет", 182_001, false)]
    [TestCase("Свет (Live)", 180_000, false)]
    [TestCase("Свет (Remix)", 180_000, false)]
    [TestCase("Свет (Cover)", 180_000, false)]
    [TestCase("Свет (Official Video)", 180_000, false)]
    [TestCase("Другая группа - Свет", 180_000, false)]
    public void Matches_RespectsVersionAndDuration_WhenComparingPublications(string title, int duration, bool matches)
    {
        var original = Recording.Identify("Луна", "Свет", 180_000, TrackKinds.Music);
        var alternative = Recording.Identify(" луна   - Topic ", title, duration, TrackKinds.Music);

        original!.Matches(alternative).Should().Be(matches);
    }

    [TestCase("", "Свет", 180_000, TrackKinds.Music)]
    [TestCase("YouTube", "Свет", 180_000, TrackKinds.Music)]
    [TestCase("Яндекс Музыка", "Свет", 180_000, TrackKinds.Music)]
    [TestCase("Луна", "", 180_000, TrackKinds.Music)]
    [TestCase("Луна", "Свет", 0, TrackKinds.Music)]
    [TestCase("Луна", "Свет", 180_000, TrackKinds.Uncertain)]
    [TestCase("Луна", "Свет", 180_000, TrackKinds.Mix)]
    public void Identify_LeavesRecordingSeparate_WhenMetadataIsInsufficient(
        string artist, string title, int duration, string kind)
    {
        Recording.Identify(artist, title, duration, kind).Should().BeNull();
    }
}
