using AwesomeAssertions;
using Musx.Core.Catalog;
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

    [TestCase("Sun (Remastered)")]
    [TestCase("Sun (Ремастер 2022)")]
    public void SameRecording_RequiresConfirmation_WhenRemasterLabelsMatch(string title)
    {
        var first = Publication("a", title);
        var second = Publication("b", title);
        var confirmed = CatalogSnapshot.Create([("a", "b", true)]);

        first.SameRecording(second, CatalogSnapshot.Empty).Should().BeFalse();
        first.SameRecording(second, confirmed).Should().BeTrue();
        first.SameRecording(Search, confirmed).Should().BeFalse();
    }

    [Test]
    public void Allows_LeavesFeedbackAndLikesAtTheirPublication_WhenCatalogIsUnavailable()
    {
        var feedback = new WaveFeedback { TrackId = Other.TrackId, Artist = Other.Artist };
        var unavailable = CatalogSnapshot.Unavailable.WithSuspended(["unrelated"]);

        var profile = new WaveProfile([], [feedback], [Search.TrackId], [], Now, [Search, Other], catalog: unavailable);

        Search.SameRecording(Other, CatalogSnapshot.Empty).Should().BeTrue();
        Search.SameRecording(Other, unavailable).Should().BeFalse();
        Search.SameRecording(Audio, unavailable).Should().BeTrue();
        profile.Allows(Audio).Should().BeTrue();
        profile.Allows(Other).Should().BeFalse();
        profile.Category(Search).Should().Be(WaveCategories.Favorite);
        profile.Category(Other).Should().Be(WaveCategories.New);
    }

    [Test]
    public void Pick_ProtectsBothLikedPublications_WhenVideoHasAnIntro()
    {
        var clip = Publication("clip", "Sun (Music Video)", 208_000);
        var snapshot = CatalogSnapshot.Create([(clip.TrackId, Other.TrackId, true)]);
        var heard = Play(clip.TrackId, 208_000, clip.Artist, duration: 208_000);
        var profile = new WaveProfile([heard], [], [clip.TrackId, Other.TrackId], [], Now, catalog: snapshot);

        var picked = profile.Pick([new(1, [clip, Other])], [], [], 2);

        picked.Should().BeEmpty();
        profile.Category(Other).Should().Be(WaveCategories.Favorite);
        profile.Preference(Other.TrackId).Should().Be(5);
        profile.Protected(Other).Should().BeTrue();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Pick_KeepsBothSongs_WhenCatalogSeparatesMatchingMetadata(bool suspended)
    {
        var snapshot = CatalogSnapshot.Create([(Search.TrackId, Other.TrackId, suspended)],
            suspended: suspended ? [Other.TrackId] : []);
        var profile = new WaveProfile([], [], [Search.TrackId], [], Now, [Search, Other], catalog: snapshot);

        var picked = profile.Pick([new(1, [Search, Other])], [], [], 2);

        picked.Should().BeEquivalentTo(Search.TrackId, Other.TrackId);
        profile.Category(Other).Should().Be(WaveCategories.New);
        profile.Unused([Other], [Search]).Should().Equal(Other);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Allows_DoesNotPropagateFeedbackAcrossAThirdPublication_WhenCatalogSeparatesVersions(bool bridgeFirst)
    {
        var snapshot = CatalogSnapshot.Create([(Search.TrackId, Other.TrackId, false)]);
        var feedback = new WaveFeedback { TrackId = Search.TrackId, Artist = Search.Artist };
        var middle = Publication("third", "Sun");
        WaveCandidate[] known = bridgeFirst ? [middle, Search, Other] : [Search, middle, Other];

        var profile = new WaveProfile([], [feedback], [], [], Now, known, catalog: snapshot);

        profile.Allows(Search).Should().BeFalse();
        profile.Allows(Other).Should().BeTrue();
    }

    [Test]
    public void Pick_KeepsAvailableCopy_WhenOtherPublicationIsHidden()
    {
        var snapshot = CatalogSnapshot.Create([(Audio.TrackId, Other.TrackId, true)], hidden: [Audio.TrackId]);
        var profile = new WaveProfile([], [], [], [], Now, catalog: snapshot);

        var picked = profile.Pick([new(1, [Audio, Other])], [], [], 2);

        picked.Should().Equal(Other.TrackId);
    }

    [Test]
    public void Pick_KeepsBothGroups_WhenAnAmbiguousPublicationRanksFirst()
    {
        var snapshot = CatalogSnapshot.Create([(Search.TrackId, Other.TrackId, false)]);
        var middle = Publication("third", "Sun");
        WaveCandidate[] songs = [middle, Search, Other];
        var profile = new WaveProfile([], [], [], [], Now, songs, catalog: snapshot);

        var picked = profile.Pick([new(1, songs)], [], [], 2);

        picked.Should().BeEquivalentTo(middle.TrackId, Other.TrackId);
    }

    [Test]
    public void Unused_KeepsTheSeparateVersion_WhenAnAmbiguousPublicationIsQueued()
    {
        var snapshot = CatalogSnapshot.Create([(Search.TrackId, Other.TrackId, false)]);
        var middle = Publication("third", "Sun");
        var profile = new WaveProfile([], [], [], [], Now, [Search, middle, Other], catalog: snapshot);

        var unused = profile.Unused([Other, Search], [middle]);

        unused.Should().Equal(Other);
    }

    [Test]
    public void Pick_DoesNotMergeSeparatedVersions_WhenOnlyTheThirdPublicationWasInTheLibrary()
    {
        var snapshot = CatalogSnapshot.Create([(Search.TrackId, Other.TrackId, false)]);
        var middle = Publication("third", "Sun");
        var profile = new WaveProfile([], [], [], [], Now, [middle], catalog: snapshot);

        var picked = profile.Pick([new(1, [Search, Other])], [], [], 2);

        picked.Should().BeEquivalentTo(Search.TrackId, Other.TrackId);
    }

    [Test]
    public void Allows_AppliesCorrectedMembership_WhenAListenerLikedOriginalAndDeclinedRemix()
    {
        var feedback = new WaveFeedback { TrackId = Other.TrackId, Artist = Other.Artist };
        var grouped = CatalogSnapshot.Create([(Search.TrackId, Other.TrackId, true)]);
        var split = CatalogSnapshot.Create([(Search.TrackId, Other.TrackId, false)]);

        var before = new WaveProfile([], [feedback], [Search.TrackId], [], Now, [Search, Other], catalog: grouped);
        var after = new WaveProfile([], [feedback], [Search.TrackId], [], Now, [Search, Other], catalog: split);

        before.Allows(Search).Should().BeFalse();
        after.Allows(Search).Should().BeTrue();
        after.Allows(Other).Should().BeFalse();
        after.Category(Search).Should().Be(WaveCategories.Favorite);
        after.Category(Other).Should().Be(WaveCategories.New);
    }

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
