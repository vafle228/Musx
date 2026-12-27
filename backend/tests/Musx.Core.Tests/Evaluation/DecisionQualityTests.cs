using AwesomeAssertions;
using Musx.Core.Evaluation;
using NUnit.Framework;

namespace Musx.Core.Tests.Evaluation;

public sealed class DecisionQualityTests
{
    [TestCase("same", 597, false)]
    [TestCase("same", 598, true)]
    [TestCase("different", 298, false)]
    [TestCase("different", 299, true)]
    [TestCase("source", 299, true)]
    public void Evaluate_UsesExactOneSidedLimit_ForIndependentDecisions(string kind, int n, bool eligible)
    {
        DecisionQuality.Evaluate(kind, n, n, 0, 0, true).Eligible.Should().Be(eligible);
    }

    [Test]
    public void Evaluate_CannotPassByOmittingAnUncertainDecision_AtTheThreshold()
    {
        DecisionQuality.Evaluate("same", 599, 598, 0, 1, true).Eligible.Should().BeFalse();
        DecisionQuality.Evaluate("same", 600, 598, 0, 0, true).Eligible.Should().BeFalse();
        DecisionQuality.Evaluate("same", 598, 598, 0, 0, false).Eligible.Should().BeFalse();
    }

    [Test]
    public void Evaluate_ShowsConservativeLimit_WhenAnAnswerIsMissing()
    {
        var result = DecisionQuality.Evaluate("same", 599, 598, 0, 1, true);

        result.Lower.Should().Be(DecisionQuality.LowerBound(599, 1));
        result.Lower.Should().BeLessThan(0.995);
        result.Eligible.Should().BeFalse();
    }

    [Test]
    public void LowerBound_HandlesErrors_WithoutRoundingTheThreshold()
    {
        // Для двух наблюдений и одного успеха P(X≥1)=1-(1-p)^2.
        DecisionQuality.LowerBound(2, 1).Should().BeApproximately(1 - Math.Sqrt(0.95), 1e-12);
        DecisionQuality.LowerBound(1000, 1).Should().BeGreaterThan(0.995);
        DecisionQuality.LowerBound(900, 1).Should().BeLessThan(0.995);
    }
}
