using AwesomeAssertions;
using Musx.Core.Catalog;
using NUnit.Framework;

namespace Musx.Core.Tests.Catalog;

public sealed class RecordingGroupTests
{
    [Test]
    public void Measure_CountsAllWrongPairs_WhenOneEdgeJoinsTwoGroupsOfTen()
    {
        var truth = Enumerable.Range(0, 20).ToDictionary(i => $"track{i}", i => i < 10 ? "a" : "b");
        var pairs = Enumerable.Range(1, 19).Select(i => ($"track{i - 1}", $"track{i}", true)).ToArray();
        var snapshot = CatalogSnapshot.Create(pairs);

        var errors = GroupingErrors.Measure(snapshot, truth);

        errors.Should().Be(new GroupingErrors(1, 100));
    }

    [Test]
    public void Conflicts_RejectsOnlyIncompatibleLinks_WhenTwoBridgesBypassTheSameManualBan()
    {
        (string Left, string Right, bool Same)[] fixedPairs = [("a", "b", true), ("c", "d", true), ("b", "c", false)];
        var automatic = new[] { ("x", "a"), ("x", "d"), ("y", "b"), ("y", "c"), ("e", "f") }
            .Select(pair => (Guid.NewGuid(), pair.Item1, pair.Item2, true)).ToArray();

        var conflicts = RecordingGroups.Conflicts(fixedPairs, automatic);

        conflicts.Should().BeEquivalentTo(automatic.Take(4).Select(pair => pair.Item1));
    }

    [TestCase("Sun (Remix)", "SUN remix [Official Video]", false)]
    [TestCase("Sun", "Sun [Live]", true)]
    [TestCase("Sun [Remastered 2021]", "Sun [Remastered 2022]", true)]
    [TestCase("Sun (Artist A Remix)", "Sun (Artist B Remix)", true)]
    [TestCase("Sun (Speed Up)", "Sun (Slowed)", true)]
    public void Changed_DistinguishesTreatmentFromPresentation_WhenTitleChanges(string before, string after, bool changed)
    {
        RecordingVersion.Changed(before, after, null, null).Should().Be(changed);
    }
}
