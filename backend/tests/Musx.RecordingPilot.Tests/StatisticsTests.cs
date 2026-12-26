using AwesomeAssertions;
using Musx.RecordingPilot.Analysis;
using NUnit.Framework;

namespace Musx.RecordingPilot.Tests;

[TestFixture]
public sealed class StatisticsTests
{
    [Test]
    public void Count_IncludesMissedCandidates_WhenCalculatingRecall()
    {
        var copies = Example.Load().Where(pair => pair.Eligible).Take(3).ToArray();
        Result[] results =
        [
            Prediction(copies[0], 1),
            Prediction(copies[1], 0.83),
            Prediction(copies[2], 0.60)
        ];

        var stats = Statistics.Count(results, r => r.Scores.FingerprintCandidate, r => r.Scores.FingerprintCopy);

        stats.MissedInSelection.Should().Be(1);
        stats.SelectedWithoutCopy.Should().Be(1);
        stats.Recall.Should().Be(1d / 3);
    }

    [Test]
    public void Count_LeavesPrecisionUnknown_WhenOnlyUnverifiedPairsWereProposed()
    {
        var example = Example.Load().First(pair => pair.Expected == Answer.Unknown);
        var score = Prediction(example, 1);

        var stats = Statistics.Count([score], _ => true, _ => true);

        stats.UnlabeledPairs.Should().Be(1);
        stats.UnverifiedProposals.Should().Be(1);
        stats.Errors.Should().Be(0);
        stats.Precision.Should().BeNull();
        stats.Recall.Should().BeNull();
    }

    [Test]
    public void Count_ReportsUnlabeledPairs_EvenWhenNoCopyIsProposed()
    {
        var examples = Example.Load().Where(pair => !pair.HasAudioB).Select(pair => Prediction(pair, 0)).ToArray();

        var stats = Statistics.Count(examples, _ => true, _ => false);

        stats.UnlabeledPairs.Should().Be(5);
        stats.UnverifiedProposals.Should().Be(0);
        stats.SelectedWithoutCopy.Should().Be(10);
    }

    private static Result Prediction(Example example, double similarity)
    {
        var (a, b) = Card.Create(example, 20000, 20000);
        var scores = new Evidence(false, false, new FingerprintMatch(similarity, 0), null);

        return new Result(example, a, b, scores, 20000, 20000);
    }
}
