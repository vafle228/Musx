using AwesomeAssertions;
using Musx.Core.Recognition;
using Musx.Core.Tests.Recognition.Fixtures;
using NUnit.Framework;

namespace Musx.Core.Tests.Recognition;

public class RecordingMatcherTests
{
    [Test]
    public void Compare_SelectsButDoesNotMerge_WhenOnlyAnExternalIdMatches()
    {
        var a = new RecordingProfile("Test", "Band", 12_000, [], "shared");
        var b = new RecordingProfile("Other", "Artist", 30_000, [], "shared");

        var result = RecordingMatcher.Compare(a, b);

        result.Candidate.Should().BeTrue();
        result.Outcome.Should().Be(RecognitionOutcome.Insufficient);
    }

    [Test]
    public void Compare_SelectsPastTitleAndAlias_WhenArtistChangedName()
    {
        var a = new RecordingProfile("Test (Official Video)", "Band - Topic", 12_000, []);
        var b = new RecordingProfile("New", "Artist", 12_000, [], Aliases: ["Band"], PreviousTitles: ["Test"]);

        var result = RecordingMatcher.Compare(a, b);

        result.Candidate.Should().BeTrue();
        result.Outcome.Should().Be(RecognitionOutcome.Insufficient);
    }

    [TestCase("Test", RecognitionOutcome.Copy)]
    [TestCase("Test (Remix)", RecognitionOutcome.Conflict)]
    public void Compare_RequiresCompatibleVersion_ForTrustedLinkWithoutAudio(string title, RecognitionOutcome expected)
    {
        var a = new RecordingProfile("Test", "Band", 12_000, []);
        var b = a with { Title = title };

        var result = RecordingMatcher.Compare(a, b, directLink: true);

        result.Outcome.Should().Be(expected);
    }

    [Test]
    public void Compare_RecognizesAnonymousReupload_AfterSavingFingerprintAndChangingGain()
    {
        var a = Probe.Profile("Test", AudioFingerprint.Decode(Probe.Analyze().Encode()));
        var b = Probe.Profile("Другое", Probe.Analyze(gain: 0.5)) with { Artist = "" };

        var result = RecordingMatcher.Compare(a, b);

        result.Candidate.Should().BeTrue();
        result.Outcome.Should().Be(RecognitionOutcome.Copy);
    }

    [Test]
    public void Compare_DefersCopy_WhenThereIsAMiddleGap()
    {
        var start = Probe.Analyze();
        var end = Probe.Analyze(seed: 4, startMs: 13_000);
        var a = new RecordingProfile("A", "Artist", 25_000, [end, start, start]);

        var result = RecordingMatcher.Compare(a, a);

        result.Outcome.Should().Be(RecognitionOutcome.Insufficient);
    }

    [Test]
    public void Compare_FlagsContradiction_WhenAlreadyHeardSectionHasSpatialProcessing()
    {
        var left = Probe.Profile("A", Probe.Analyze()) with { DurationMs = 25_000 };
        var right = Probe.Profile("A", Probe.Analyze(spatial: true)) with { DurationMs = 25_000 };

        var result = RecordingMatcher.Compare(left, right);

        result.Outcome.Should().Be(RecognitionOutcome.Conflict);
        result.Reason.Should().Be("partial-conflict");
    }

    [Test]
    public void Compare_RejectsTrustedLink_WhenEditionFieldsConflict()
    {
        var left = new RecordingProfile("A", "Artist", 12_000, [], Version: "2015 Remaster");
        var right = left with { Version = "2020 Remaster" };

        var result = RecordingMatcher.Compare(left, right, directLink: true);

        result.Outcome.Should().Be(RecognitionOutcome.Conflict);
    }

    [TestCase("Sun (2015 Remaster)", "Sun (2020 Remaster)", RecognitionOutcome.Conflict)]
    [TestCase("Sun Remastered 2015", "Sun Remastered 2020", RecognitionOutcome.Conflict)]
    [TestCase("Sun (Artist A Remix)", "Sun (Artist B Remix)", RecognitionOutcome.Conflict)]
    [TestCase("Sun [Live at North]", "Sun [Live at South]", RecognitionOutcome.Conflict)]
    [TestCase("Sun (2015 Remaster)", "Sun [Remastered 2015] (Official Video)", RecognitionOutcome.Copy)]
    public void Compare_ChecksEditionsInTitles_WhenDirectLinkLacksVersionFields(
        string first, string second, RecognitionOutcome expected)
    {
        var a = new RecordingProfile(first, "Artist", 12_000, []);
        var b = a with { Title = second };

        var result = RecordingMatcher.Compare(a, b, directLink: true);

        result.Outcome.Should().Be(expected);
    }

    [Test]
    public void Compare_RejectsIncompatibleOverlaps_WhenAnotherVersionIsMixedIn()
    {
        var a = Probe.Profile("A", Probe.Analyze());
        var b = a with { Fragments = [a.Fragments[0], Probe.Analyze(seed: 8)] };

        var result = RecordingMatcher.Compare(a, b);

        result.Outcome.Should().Be(RecognitionOutcome.Conflict);
    }

    [Test]
    public void Compare_UsesLatePassages_WhenFingerprintMatchesBeyondTwoMinutes()
    {
        var a = Probe.Profile("Long set", Probe.Analyze(seconds: 130));
        var b = Probe.Profile("Long set", Probe.Analyze(seconds: 130, changeAt: 128));

        var result = RecordingMatcher.Compare(a, b);

        result.Outcome.Should().Be(RecognitionOutcome.Conflict);
        result.Reason.Should().Be("changed-passage");
    }

    [Test]
    public void Compare_OnlyConfirmsDifference_WhenDirectionIsUnknown()
    {
        var a = Probe.Profile("Song", Probe.Analyze());
        var b = Probe.Profile("Song", Probe.Analyze(tempo: 0.85));

        var result = RecordingMatcher.Compare(a, b);

        result.Outcome.Should().Be(RecognitionOutcome.Different);
    }

    [Test]
    public void Compare_SelectsRemixAsImmediateSource_WhenItsPlaybackSlowsDown()
    {
        var a = Probe.Profile("Test (Remix)", Probe.Analyze());
        var b = Probe.Profile("Test (Remix) (Slowed)", Probe.Analyze(tempo: 0.85));
        var original = a with { Title = "Test" };

        var forward = RecordingMatcher.Compare(a, b);
        var reverse = RecordingMatcher.Compare(b, a);
        var unrelated = RecordingMatcher.Compare(b, original);

        forward.Outcome.Should().Be(RecognitionOutcome.DerivedRight);
        reverse.Outcome.Should().Be(RecognitionOutcome.DerivedLeft);
        unrelated.Outcome.Should().Be(RecognitionOutcome.Different);
    }

    [TestCase(7)]
    [TestCase(13)]
    public void Compare_IdentifiesEachSource_WhenMashupContainsTwoLayers(int seed)
    {
        var source = Probe.Profile("Test", Probe.Analyze(seed: seed));
        var mashup = Probe.Profile("Test Mashup", Probe.Analyze(mix: 13));

        var result = RecordingMatcher.Compare(source, mashup);

        result.Outcome.Should().Be(RecognitionOutcome.DerivedRight);
    }

    [Test]
    public void Compare_DoesNotGuessSource_WhenFingerprintsDisagree()
    {
        var a = Probe.Profile("Song", Probe.Analyze());
        var b = Probe.Profile("Song", Probe.Analyze(seed: 11));

        var result = RecordingMatcher.Compare(a, b);

        result.Outcome.Should().Be(RecognitionOutcome.Unknown);
    }

    [Test]
    public void Compare_RejectsSpatialEdit_EvenWithIdenticalChromaprint()
    {
        var a = Probe.Profile("Test", Probe.Analyze());
        var b = Probe.Profile("Test", Probe.Analyze(spatial: true));

        var result = RecordingMatcher.Compare(a, b);

        result.Outcome.Should().NotBe(RecognitionOutcome.Copy);
    }

    [Test]
    public void Compare_PropagatesCancellation_BeforeReadingFragments()
    {
        var profile = new RecordingProfile("Test", "Artist", 20_000, []);

        var compare = () => RecordingMatcher.Compare(profile, profile, new CancellationToken(true));

        compare.Should().Throw<OperationCanceledException>();
    }
}
