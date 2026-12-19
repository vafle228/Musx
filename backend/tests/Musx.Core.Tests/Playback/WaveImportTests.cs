using AwesomeAssertions;
using Musx.Core.Playback;
using NUnit.Framework;
using static Musx.Core.Tests.Playback.Fixtures.WaveData;

namespace Musx.Core.Tests.Playback;

[TestFixture]
public sealed class WaveImportTests
{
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
