using AwesomeAssertions;
using NUnit.Framework;

namespace Musx.RecordingPilot.Tests;

[TestFixture]
public sealed class ExampleTests
{
    [Test]
    public void Load_ContainsDistinctPairs_WhenExpandingTrainingExamples()
    {
        var pairs = Example.Load();

        pairs.Should().HaveCount(164);
        pairs.Count(p => p.Eligible).Should().Be(56);
        pairs.Where(p => p.B != "-").Select(p => (p.Seed, string.Join("/", new[] { p.A, p.B }.Order())))
            .Should().OnlyHaveUniqueItems();
    }
}
