using AwesomeAssertions;
using Musx.Core.Playback;
using Musx.Core.Tests.Playback.Fakes;
using NUnit.Framework;
using static Musx.Core.Tests.Playback.Fixtures.WaveData;

namespace Musx.Core.Tests.Playback;

[TestFixture]
public sealed class WaveModeTests
{
    [TestCase(WaveModes.Familiar)]
    [TestCase(WaveModes.Balanced)]
    [TestCase(WaveModes.Discovery)]
    public void Pick_PlaysDiscoveries_WhenHistoryAndLikesAreEmpty(string mode)
    {
        var profile = new WaveProfile([], [], [], [], Now, mode: mode);

        var result = profile.Pick([new(1, [Song("new")])], [], [], 1);

        result.Should().Equal("new");
    }

    [Test]
    public void Pick_MovesOnlyTheMissingShareToFamiliar_WhenThereAreThreeFavorites()
    {
        var history = Intervening(50).ToList();
        var familiar = Enumerable.Range(0, 20).Select(i => Play($"k{i}")).ToList();
        var favorites = new[] { "a", "b", "c" };
        var songs = familiar.Select(play => Song(play.TrackId)).Concat(favorites.Select(id => Song(id)))
            .Concat(Enumerable.Range(0, 20).Select(i => Song($"n{i}"))).ToArray();
        var profile = new WaveProfile(familiar.Concat(history), [], favorites, [], Now, mode: WaveModes.Familiar);

        var selected = profile.Pick([new(1, songs)], [], [], 20);

        selected.Intersect(favorites).Should().HaveCount(3);
        selected.Count(id => id.StartsWith('k')).Should().Be(13);
        selected.Count(id => id.StartsWith('n')).Should().Be(4);
    }

    [Test]
    public void Pick_ReplacesMissingDiscoveriesWithFamiliar_BeforeFavorites()
    {
        var history = Intervening(50).Prepend(Play("known"));
        var profile = new WaveProfile(history, [], ["favorite"], [], Now, mode: WaveModes.Discovery);

        var selected = profile.Pick([new(1, [Song("favorite"), Song("known")])], [], [], 1);

        selected.Should().Equal("known");
    }

    [Test]
    public void Pick_KeepsFirstCategoryInTheWindow_IfTheListenerLikesTheSongAfterTwentySeconds()
    {
        var first = Play("song", 20_000, category: WaveCategories.New);
        var profile = new WaveProfile([first], [], ["song", "favorite"], [], Now);

        var selected = profile.Pick([new(1, [Song("favorite"), Song("new")])], [], [], 1);

        profile.Category(Song("song")).Should().Be(WaveCategories.Favorite);
        selected.Should().Equal("favorite");
    }

    [Test]
    public void Pick_RestartsSharesButKeepsSessionAndGap_WhenModeChanges()
    {
        var first = Play("song", category: WaveCategories.New, start: Now.AddMinutes(-1));
        var previous = new WaveProfile([first], [], ["favorite"], [], Now);
        var changed = new WaveProfile([first], [], ["favorite"], [], Now, modeSince: Now);
        var source = new WaveRanking(1, [Song("favorite"), Song("new")]);

        previous.Pick([source], [], [], 1).Should().Equal("favorite");
        changed.Pick([source], [], [], 1).Should().Equal("new");
        changed.CurrentWeight.Should().Be(previous.CurrentWeight).And.BePositive();
        changed.Protected(Song("song")).Should().BeTrue();
    }

    [Test]
    public void Pick_CountsOneAutomaticPlay_WhenResumingAndLooping()
    {
        var first = Play("song", category: WaveCategories.New, entry: "same");
        var replay = Play("song", entry: "same");
        var manual = Play("manual", chosen: true);
        var profile = new WaveProfile([first, replay, manual], [], ["favorite"], [], Now);
        WaveCandidate[] planned = [Song("upcoming"), Song("manual2") with { Manual = true }];

        var selected = profile.Pick([new(1, [Song("favorite"), Song("new")])], [], planned, 1);

        selected.Should().Equal("favorite");
    }

    [Test]
    public void Pick_AvoidsTheSameArtistOnBothSidesOfAFixedEntry_EvenForAFavorite()
    {
        var profile = new WaveProfile([], [], ["favorite"], [], Now, mode: WaveModes.Familiar);
        WaveCandidate?[] positions = [null, Song("fixed", "Nova - Topic") with { Manual = true }, null];
        var source = new WaveRanking(1, [Song("favorite", "Nova"), Song("Mira"), Song("Atlas")]);

        var selected = profile.Pick([source], [], positions, 2);

        selected.Should().BeEquivalentTo("Mira", "Atlas");
    }

    [TestCase(0, 0.3)]
    [TestCase(30, 0.225)]
    [TestCase(60, 0.15)]
    [TestCase(90, 0.075)]
    [TestCase(120, 0)]
    public void CurrentWeight_FadesLinearly_FromLastSound(int pause, double weight)
    {
        var history = Enumerable.Range(0, 11).Select(i => Play($"song{i}", last: Now));

        var profile = new WaveProfile(history, [], [], [], Now.AddMinutes(pause));

        profile.LastSoundAt.Should().Be(Now);
        profile.CurrentWeight.Should().BeApproximately(weight, 1e-10);
    }

    [TestCase(60, 0.165)]
    [TestCase(120, 0.03)]
    public void CurrentWeight_KeepsOnlyRemainingInfluence_WhenPlaybackResumes(int pause, double weight)
    {
        var resume = Now.AddMinutes(pause);
        var history = Enumerable.Range(0, 10).Select(i => Play($"song{i}", last: Now)).Append(Play("new", start: resume));

        var profile = new WaveProfile(history, [], [], [], resume);

        profile.CurrentWeight.Should().BeApproximately(weight, 1e-10);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void CurrentWeight_PreservesSilenceInsideTheSameEntry_AfterTheFirstProgressUpdate(bool anotherDevice)
    {
        var first = Play("song", 60_000, start: Now, last: Now.AddMinutes(1), entry: "same");
        var history = Enumerable.Range(0, 9).Select(i => Play($"song{i}", last: Now)).Append(first).ToList();
        var resumed = Now.AddMinutes(61);
        var progress = resumed.AddSeconds(15);
        var paused = new WaveProfile(history, [], [], [], resumed);

        if (anotherDevice)
            history.Add(Play("song", 15_000, start: resumed, last: progress, entry: "same"));
        else
            first.TryUpdate(1, 75_000, 75_000, now: progress);
        var after = new WaveProfile(history, [], [], [], progress);

        after.LastSoundAt.Should().Be(progress);
        paused.CurrentWeight.Should().BeApproximately(0.15, 1e-10);
        after.CurrentWeight.Should().BeApproximately(paused.CurrentWeight, 1e-10);
    }

    [Test]
    public void CurrentWeight_ClampsPlaybackTime_WhenMergedReportsExceedTheWallClock()
    {
        var first = Play("song", long.MaxValue, start: Now, last: Now.AddMinutes(1), entry: "same");
        var second = Play("song", 15_000, start: Now, last: Now.AddMinutes(1), entry: "same");

        var profile = new WaveProfile([first, second], [], [], [], Now.AddMinutes(1));

        profile.CurrentWeight.Should().BeApproximately(0.03, 1e-10);
        profile.Preference("song").Should().BePositive();
    }

    [Test]
    public void CurrentWeight_ClearsOnlySessionInfluence_WhenMoodChanges()
    {
        var first = Play("song", start: Now.AddMinutes(-10));

        var profile = new WaveProfile([first], [], [], [], Now, moodSince: Now);

        profile.CurrentWeight.Should().Be(0);
        profile.Preference("song").Should().BePositive();
        profile.Protected(Song("song")).Should().BeTrue();
    }

    [Test]
    public void Pick_PrefersNewArtistsOnlyInDiscovery_WhenOtherWeightsMatch()
    {
        var known = Song("liked", "known");
        WaveRanking[] sources = [new(1, [Song("first", "known")]), new(1, [Song("other")])];
        var balanced = new WaveProfile([], [], ["liked"], [], Now, [known], random: new FixedRandom());
        var discovery = new WaveProfile([], [], ["liked"], [], Now, [known],
            mode: WaveModes.Discovery, random: new FixedRandom());

        balanced.Pick(sources, [], [], 1).Should().Equal("first");
        discovery.Pick(sources, [], [], 1).Should().Equal("other");
        discovery.Category(Song("first", "known")).Should().Be(WaveCategories.New);
    }

    [Test]
    public void Pick_GivesTheLowerRankedSongAChance_WithoutLosingTheWeightAdvantage()
    {
        var profile = new WaveProfile([], [], [], [], Now, random: new Random(31));
        WaveRanking[] sources = [new(2, [Song("heavy")]), new(1, [Song("light")])];

        var heavy = Enumerable.Range(0, 1000).Count(_ => profile.Pick(sources, [], [], 1).Single() == "heavy");

        heavy.Should().BeInRange(600, 730);
    }
}
