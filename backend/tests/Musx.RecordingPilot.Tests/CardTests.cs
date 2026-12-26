using AwesomeAssertions;
using NUnit.Framework;

namespace Musx.RecordingPilot.Tests;

[TestFixture]
public sealed class CardTests
{
    [TestCase("Linkin Park", "Numb (Official Music Video) [4K UPGRADE] – Linkin Park", 188000,
        "Linkin Park", "Numb", 187520, null)]
    [TestCase("Группа КИНО", "Группа крови", 236000, "КИНО", "Группа крови", 235100, "КИНО")]
    [TestCase("Basta - Topic", "Сансара (Acoustic Version)", 247000, "Баста", "Сансара (Acoustic Version)",
        246620, "Баста")]
    public void IsCandidate_RetrievesRegressionPair_WhenBaselineMissesIt(string artistA, string titleA, long durationA,
        string artistB, string titleB, long durationB, string? alias)
    {
        var a = new Card(artistA, titleA, durationA, Alias: alias);
        var b = new Card(artistB, titleB, durationB);

        var candidate = a.IsCandidate(b);

        a.Matches(b).Should().BeFalse();
        candidate.Should().BeTrue();
        b.IsCandidate(a).Should().BeTrue();
    }

    [TestCase("Numb (Live)")]
    [TestCase("Numb (Slowed + Reverb)")]
    [TestCase("Numb (Remaster)")]
    public void IsCandidate_PreservesVersion_WhenStrippingVideoSuffix(string version)
    {
        var video = new Card("Linkin Park", $"{version} (Official Music Video)", 188000);
        var studio = new Card("Linkin Park", "Numb", 187520);

        var candidate = video.IsCandidate(studio);

        candidate.Should().BeFalse();
    }
}
