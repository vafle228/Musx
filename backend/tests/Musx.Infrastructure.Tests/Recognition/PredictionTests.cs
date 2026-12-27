using AwesomeAssertions;
using Musx.Infrastructure.Persistence.Recognition;
using NUnit.Framework;

namespace Musx.Infrastructure.Tests.Recognition;

public sealed class PredictionTests
{
    [TestCase("Remix", "remix")]
    [TestCase("Remastered 2020", "remaster")]
    [TestCase("Live", "live")]
    [TestCase("Cover", "cover")]
    [TestCase("Acoustic", "acoustic")]
    [TestCase("Slowed", "slowed")]
    [TestCase("Sped Up", "sped")]
    [TestCase("Nightcore", "nightcore")]
    [TestCase("Reverb", "reverb")]
    [TestCase("Bass Boosted", "boosted")]
    [TestCase("8D Audio", "spatial")]
    [TestCase("Mash Up", "mashup")]
    [TestCase("Radio Edit", "edit")]
    [TestCase("Clean", "clean")]
    [TestCase("Slowed + Reverb", "combined")]
    [TestCase("Deluxe", "version")]
    public void ScenarioFor_SeparatesTreatments_WhenOnlyOneProviderLabelsTheVersion(string version, string expected)
    {
        var first = Card("video");
        var second = Card("ym:42") with { Version = version };

        Prediction.ScenarioFor(first, second).Should().Be(expected + "/cross");
        Prediction.ScenarioFor(second, first).Should().Be(expected + "/cross");
    }

    [TestCase("Sun", "Sun (Official Video)", "music")]
    [TestCase("Sun (Remix)", "Sun (Ремикс)", "remix")]
    [TestCase("Sun (Remix)", "Sun (Slowed Remix)", "combined")]
    [TestCase("Sun (Live)", "Sun (Remaster)", "combined")]
    public void ScenarioFor_UsesBothTitles_WhenVersionFieldsAreMissing(string left, string right, string expected)
    {
        var first = Card("video") with { Title = left };
        var second = Card("audio") with { Title = right };

        Prediction.ScenarioFor(first, second).Should().Be(expected + "/youtube");
    }

    [Test]
    public void ScenarioFor_KeepsSetsSeparate_WhenTheirTitleAlsoContainsATreatment()
    {
        var set = Card("ym:42") with { Title = "Live at North", Kind = "mix" };

        Prediction.ScenarioFor(set, Card("ym:43")).Should().Be("mix/yandex");
    }

    private static AnalysisCard Card(string id) =>
        new(id, Guid.NewGuid(), "music", null, "Sun", "Mira", 12000, [], [], null);
}
