using AwesomeAssertions;
using Musx.Core.Playback;
using Musx.Core.Tests.Playback.Fakes;
using NUnit.Framework;
using static Musx.Core.Tests.Playback.Fixtures.WaveData;

namespace Musx.Core.Tests.Playback;

[TestFixture]
public sealed class WaveImportTests
{
    [Test]
    public void Pick_PrefersAnotherSongByTheHintedArtist_WhenTheSourcesHaveEqualWeight()
    {
        var profile = new WaveProfile([], [], [], [], Now, random: new FixedRandom(), hints: [Song("album", "Mira")]);
        WaveRanking[] sources = [new(1, [Song("other")]), new(1, [Song("related", "Mira - Topic")])];

        var selected = profile.Pick(sources, [], [], 1);

        selected.Should().Equal("related");
    }

    [Test]
    public void TasteScore_UsesOneWeakArtistHint_WhenAnAlbumAndPlaylistsOverlap()
    {
        var song = Song("album", "Mira");
        var other = Song("other", "Mira - Topic");
        var explicitTaste = new WaveProfile([], [], [], [], Now, taste: [new(song, true)]);
        var single = new WaveProfile([], [], [], [], Now, hints: [song]);

        var profile = new WaveProfile([], [], [], [], Now, hints: [song, song, Song("copy", "mira"), other]);

        profile.TasteScore(other).Should().Be(single.TasteScore(other)).And.BePositive()
            .And.BeLessThan(explicitTaste.TasteScore(other));
        profile.TrackTaste(song).Should().BeNull();
        profile.Category(song).Should().Be(WaveCategories.New);
        profile.Preference(song.TrackId).Should().Be(0);
        profile.Protected(song).Should().BeFalse();
        profile.LastSoundAt.Should().BeNull();
        profile.CurrentWeight.Should().Be(0);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void TasteScore_KeepsTheListenersRating_WhenTheSongIsAlsoInAnImportedPlaylist(bool positive)
    {
        var song = Song("rated", "Mira");
        var other = Song("other", "Mira");
        WaveTaste[] taste = [new(song, positive)];
        var original = new WaveProfile([], [], [], [], Now, taste: taste);

        var profile = new WaveProfile([], [], [], [], Now, taste: taste, hints: [song, other]);

        profile.TasteScore(other).Should().Be(original.TasteScore(other));
        profile.TrackTaste(song).Should().Be(positive);
    }

    [Test]
    public void Pick_RejectsCopiesOfExcludedHints_WhenAnotherPlatformOffersThem()
    {
        var song = Song("original") with { Recording = new Recording("ЛУНА", "СВЕТ", 180_000) };
        var copy = song with { TrackId = "copy" };
        var profile = new WaveProfile([], [new() { TrackId = song.TrackId, Artist = song.Artist }], [], [], Now,
            hints: [song]);

        var selected = profile.Pick([new(1, [copy, Song("other")])], [], [], 2);

        selected.Should().Equal("other");
    }

    [Test]
    public void Preference_UsesEachExternalPlayOnce_WithoutChangingTheActiveSession()
    {
        var first = Play("local", start: Now.AddMinutes(-5), category: WaveCategories.New);
        var external = new WaveImport("event", Song("imported"), 180_000, Now.AddMinutes(-1), 180_000);
        var before = new WaveProfile([first], [], ["favorite"], [], Now);
        var once = new WaveProfile([first], [], ["favorite"], [], Now, imports: [external]);

        var profile = new WaveProfile([first], [], ["favorite"], [], Now,
            imports: [external, external], hints: [external.Track]);

        profile.Preference("imported").Should().Be(once.Preference("imported")).And.BePositive();
        profile.CurrentWeight.Should().Be(before.CurrentWeight).And.BePositive();
        profile.LastSoundAt.Should().Be(before.LastSoundAt);
        profile.Pick([new(1, [Song("favorite"), Song("new")])], [], [], 1).Should().Equal("favorite");
    }

    [TestCase(1, WaveCategories.New)]
    [TestCase(2, WaveCategories.New)]
    [TestCase(3, WaveCategories.Familiar)]
    public void Category_CountsDistinctDays_WithoutListeningTimes(int days, string expected)
    {
        var imports = Enumerable.Range(0, 15)
            .Select(i => new WaveImport($"play{i}", Song("song"), 180_000, Now.AddDays(-(i % days)), null));

        var profile = new WaveProfile([], [], [], [], Now, imports: imports);

        profile.Category(Song("song")).Should().Be(expected);
        profile.Confirmed(Song("song")).Should().BeFalse();
        profile.Preference("song").Should().BePositive();
        profile.Protected(Song("song")).Should().BeFalse();
        profile.LastSoundAt.Should().BeNull();
    }

    [Test]
    public void Protected_InsertsOnlyTimedEventsInOrder_WithoutAffectingSessionOrShares()
    {
        var timed = new WaveImport("play", Song("track"), 180_000, Now.AddMinutes(-1), 180_000);
        var unknown = new WaveImport("undated", Song("unknown"), 180_000, null, 180_000);
        var history = Intervening(49).Prepend(Play("first", start: Now.AddMinutes(-2)));

        var profile = new WaveProfile(history, [], [], [], Now, imports: [timed, timed, unknown]);
        var external = new WaveProfile([], [], ["favorite"], [], Now, imports: [timed, timed, unknown]);

        profile.Protected(Song("first")).Should().BeFalse();
        profile.Protected(Song("track")).Should().BeTrue();
        profile.Protected(Song("unknown")).Should().BeFalse();
        external.Confirmed(Song("track")).Should().BeFalse();
        external.Category(Song("track")).Should().Be(WaveCategories.Familiar);
        external.CurrentWeight.Should().Be(0);
        external.LastSoundAt.Should().BeNull();
        external.Pick([new(1, [Song("favorite"), Song("new")])], [], [], 1).Should().Equal("new");
    }

    [Test]
    public void Preference_GrantsOneLike_WhenSeveralPlatformsAgree()
    {
        var track = Song("first") with { Recording = new Recording("ЛУНА", "СВЕТ", 180_000) };
        var copy = track with { TrackId = "copy" };

        var profile = new WaveProfile([], [], ["first", "first", "copy"], [], Now, [track, copy]);

        profile.Preference("copy").Should().Be(3);
        profile.Category(track).Should().Be(WaveCategories.Favorite);
    }
}
