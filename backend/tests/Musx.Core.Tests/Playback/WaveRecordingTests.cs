using AwesomeAssertions;
using Musx.Core.Entities;
using Musx.Core.Playback;
using NUnit.Framework;
using static Musx.Core.Tests.Playback.Fixtures.WaveData;

namespace Musx.Core.Tests.Playback;

[TestFixture]
public sealed class WaveRecordingTests
{
    private static readonly WaveCandidate Search = Publication("yt", "Sun");
    private static readonly WaveCandidate Other = Publication("ym:42", "Sun");
    private static readonly WaveCandidate Audio = Publication("yt", "Different title");

    [TestCase(true)]
    [TestCase(false)]
    public void Pick_ProtectsTheLikedCopy_WhenPlaybackAndRadioHaveDifferentTitles(bool likeFirst)
    {
        WaveCandidate[] known = likeFirst ? [Other, Audio, Search] : [Audio, Search, Other];
        var heard = Play(Audio.TrackId, artist: Audio.Artist, title: "Different title");
        var remix = Publication("remix", "Sun (Remix)");
        var profile = new WaveProfile([heard], [], [Other.TrackId], [], Now, known, mode: WaveModes.Familiar);

        var selected = profile.Pick([new(1, [Other, remix])], [], [Audio], 2);

        selected.Should().Equal(remix.TrackId);
        profile.Protected(Other).Should().BeTrue();
        profile.Category(Audio).Should().Be(WaveCategories.Favorite);
        profile.Preference(Audio.TrackId).Should().Be(5);
    }

    [TestCase("yt")]
    [TestCase("ym:42")]
    public void Pick_RejectsBothPublications_WhenOnlyHistoryConnectsTheirMetadata(string refused)
    {
        var first = Play(Other.TrackId, 30_000, Other.Artist, title: "Sun", start: Now.AddDays(-2));
        var second = Play(Audio.TrackId, 30_000, Audio.Artist, title: "Sun", start: Now.AddDays(-1));
        var feedback = new WaveFeedback { TrackId = refused, Artist = Audio.Artist };
        var profile = new WaveProfile([second, first], [feedback], [], [], Now, [Audio, Other]);

        var selected = profile.Pick([new(1, [Search, Other])], [], [], 2, relax: true);

        profile.Confirmed(Audio).Should().BeTrue();
        profile.Confirmed(Other).Should().BeTrue();
        profile.Allows(Audio).Should().BeFalse();
        profile.Allows(Other).Should().BeFalse();
        selected.Should().BeEmpty();
    }

    [Test]
    public void Protected_CountsTwoIdsOnlyOnce_WhenHistoryConnectsPreviouslyKnownPublications()
    {
        var first = Play(Other.TrackId, artist: Other.Artist, title: "Sun");
        var second = Play(Audio.TrackId, artist: Audio.Artist, title: "Sun");
        var history = Intervening(48).Prepend(Play("original")).Append(first).Append(second);

        var profile = new WaveProfile(history, [], [], [], Now, [Other, Audio]);

        profile.Protected(Song("original")).Should().BeTrue();
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    public void Protected_DoesNotWidenTolerance_WhenIntermediatePublicationLinksTwoLengths(int first)
    {
        var middle = Publication("middle", "Sun", 182_000);
        var longer = Publication("long", "Sun", 184_000);
        WaveCandidate[] candidates = [Search, middle, longer];
        var known = candidates.Skip(first).Concat(candidates.Take(first));
        var heard = Play(Search.TrackId, artist: Search.Artist, title: "Sun");

        var profile = new WaveProfile([heard], [], [], [], Now, known);

        profile.Protected(middle).Should().BeTrue();
        profile.Protected(longer).Should().BeFalse();
    }

    private static WaveCandidate Publication(string id, string title, int duration = 180_000) =>
        Song(id, "Mira") with { Recording = Recording.Identify("Mira", title, duration, TrackKinds.Music) };
}
