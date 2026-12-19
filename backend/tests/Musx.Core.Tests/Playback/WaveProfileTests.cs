using AwesomeAssertions;
using Musx.Core.Entities;
using Musx.Core.Playback;
using Musx.Core.Tests.Playback.Fakes;
using NUnit.Framework;

namespace Musx.Core.Tests.Playback;

[TestFixture]
public sealed class WaveProfileTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-12T12:00:00Z");

    [Test]
    public void Pick_CountsCrossPlatformFavoriteOnlyOnce_WhenTheRadioReturnsTwoPublications()
    {
        var favorite = Song("yt", "Mira - Topic") with { Recording = new Recording("MIRA", "SUN", 180_000) };
        var other = Song("ym:1", "Mira") with { Recording = new Recording("MIRA", "SUN", 181_000) };
        var profile = new WaveProfile([], [], ["yt", "b"], [], Now, [favorite], random: new FixedRandom());
        var radio = new WaveRanking(2, [other, favorite, Song("a"), Song("b"), Song("c"), Song("d")]);

        var tracks = profile.Pick([radio], [], [], 6);

        tracks.Should().Equal("a", "ym:1", "c", "b", "d");
    }

    [Test]
    public void Pick_ExcludesMatchingRecordings_WhenAlreadyPlayedQueuedSkippedOrRejected()
    {
        var played = RecordingCandidate("played");
        var manual = RecordingCandidate("queued") with { Manual = true };
        var skipped = RecordingCandidate("skipped");
        var disliked = RecordingCandidate("disliked");
        var removed = RecordingCandidate("removed");
        var feedback = new WaveFeedback { TrackId = disliked.TrackId, Artist = disliked.Artist };
        var profile = new WaveProfile([], [feedback], [], [skipped], Now, [disliked]);
        var copies = new[] { played, manual, skipped, disliked, removed }
            .Select(track => track with { TrackId = "copy-" + track.TrackId });

        var tracks = profile.Pick([new WaveRanking(2, copies.Append(Song("new")))], [played], [manual], 5, [removed]);

        tracks.Should().Equal("new");
    }

    [Test]
    public void Pick_BlendsTwoFamiliarTracksWithThreeDiscoveries_WhenBothPoolsAreLarge()
    {
        var profile = new WaveProfile([], [], ["a", "b", "c"], [], Now, random: new FixedRandom());
        var candidates = new[] { "a", "b", "c", "d", "e", "f" }.Select(id => Song(id));

        var tracks = profile.Pick([new WaveRanking(1, candidates)], [], [], 5);

        tracks.Should().Equal("d", "a", "e", "b", "f");
    }

    [Test]
    public void Pick_RestoresFamiliarShare_WhenRecentDiscoveriesHaveBeenListenedTo()
    {
        var history = Enumerable.Range(0, 10).Select(i => Listen($"recent{i}", 120_000)).ToArray();
        var profile = new WaveProfile(history, [], ["favorite", "known"], [], Now);
        var recent = history.Select(row => Song(row.TrackId)).ToArray();
        WaveCandidate[] upcoming = [Song("known"), Song("a"), Song("b"), Song("c")];
        var source = new WaveRanking(1, [Song("discovery"), Song("favorite")]);

        var tracks = profile.Pick([source], recent, upcoming, 1);

        tracks.Should().Equal("favorite");
    }

    [Test]
    public void Pick_ReservesFamiliarSlotsForRecommendations_WhenManualTracksAreFavorites()
    {
        var profile = new WaveProfile([], [], ["manual", "favorite"], [], Now);
        WaveCandidate[] upcoming = [Song("manual") with { Manual = true }, Song("discovery")];
        var source = new WaveRanking(1, [Song("new"), Song("favorite")]);

        var tracks = profile.Pick([source], [], upcoming, 1);

        tracks.Should().Equal("favorite");
    }

    [Test]
    public void Pick_SpacesArtistsApart_WhenSearchReturnsTheYouTubeTopicChannel()
    {
        var profile = new WaveProfile([], [], [], [], Now);
        var source = new WaveRanking(1, [Song("a", "Mira - Topic"), Song("b", "Zoë")]);

        var tracks = profile.Pick([source], [Song("played", "Mira")], [], 1);

        tracks.Should().Equal("b");
    }

    [Test]
    public void Pick_IgnoresUncertainAndRepeatedTracks_EvenWhenLiked()
    {
        var profile = new WaveProfile([], [], ["talk", "b", "a"], [], Now, random: new FixedRandom());
        WaveCandidate[] candidates =
        [
            new("talk", "Speaker", TrackKinds.Uncertain), Song("a"), Song("b"), Song("c"), Song("c"),
            new("set", "DJ", TrackKinds.Mix)
        ];

        var tracks = profile.Pick([new WaveRanking(1, candidates)], [Song("a")], [Song("b")], 5);

        tracks.Should().Equal("c", "set");
    }

    [Test]
    public void Pick_SpacesArtistsApart_EvenIfTheirNamesDifferInCase()
    {
        var profile = new WaveProfile([], [], [], [], Now, random: new FixedRandom());
        WaveCandidate[] candidates = [Song("a", "Mira"), Song("b", "MIRA"), Song("c", "Zoë")];

        var tracks = profile.Pick([new WaveRanking(1, candidates)], [], [], 3);

        tracks.Should().Equal("a", "c", "b");
    }

    [Test]
    public void Pick_SuppressesArtistAndExcludesTrack_AfterEarlySkipOrFeedback()
    {
        var feedback = new WaveFeedback { TrackId = "b", Artist = "Bee" };
        var profile = new WaveProfile([], [feedback], ["a", "b"], [Song("a", "Ash")], Now, random: new FixedRandom());
        WaveCandidate[] candidates =
        [
            Song("a", "Ash"), Song("b", "Bee"), Song("c", "Ash - Topic"), Song("d", "Bee - Topic"), Song("e")
        ];

        var tracks = profile.Pick([new WaveRanking(1, candidates)], [], [], 5);

        tracks.Should().Equal("e", "c", "d");
    }

    [Test]
    public void Pick_AddsIndependentRanksOncePerSource_WhenPlatformsAgreeOnOneTrack()
    {
        var profile = new WaveProfile([], [], [], [], Now, random: new FixedRandom());
        var first = new WaveRanking(1, [Song("a"), Song("a"), Song("shared")]);
        var second = new WaveRanking(1, [Song("b"), Song("shared")]);

        var tracks = profile.Pick([first, second], [], [], 5);

        tracks.Should().Equal("shared", "a", "b");
    }

    [Test]
    public void Pick_DemotesOnlySimilarSongs_WhenTasteIsNegative()
    {
        var example = RecordingCandidate("first");
        var similar = Song("similar", "first - Topic");
        var copy = example with { TrackId = "copy" };
        var profile = new WaveProfile([], [], [], [], Now, taste: [new WaveTaste(example, false)], random: new FixedRandom());
        var source = new WaveRanking(1, [copy, similar, Song("other")]);

        var tracks = profile.Pick([source], [], [], 3);

        tracks.Should().Equal("copy", "other", "similar");
        profile.TasteScore(copy).Should().Be(0);
        profile.TasteScore(similar).Should().BeNegative();
    }

    [TestCase(true)]
    [TestCase(false)]
    public void TasteScore_AffectsOtherSongsIndependentlyOfLikes_WhenRatingTheSameRecording(bool positive)
    {
        var liked = RecordingCandidate("liked");
        var copy = liked with { TrackId = "copy" };
        var similar = Song("similar", "liked - Topic");
        WaveTaste[] taste = [new(copy, positive)];

        var both = new WaveProfile([], [], [liked.TrackId], [], Now, [liked], taste);
        var tasteOnly = new WaveProfile([], [], [], [], Now, [liked], taste);
        var likeOnly = new WaveProfile([], [], [liked.TrackId], [], Now, [liked]);

        both.TasteScore(liked).Should().Be(0);
        both.Preference(liked.TrackId).Should().Be(likeOnly.Preference(liked.TrackId)).And.Be(3);
        both.TasteScore(similar).Should().Be(tasteOnly.TasteScore(similar));
        Math.Sign(both.TasteScore(similar)).Should().Be(positive ? 1 : -1);
        tasteOnly.Preference(liked.TrackId).Should().Be(0);
        likeOnly.TasteScore(similar).Should().Be(0);
    }

    [Test]
    public void Pick_ExcludesTheRecordingDespiteLikesAndTaste_AfterExplicitFeedback()
    {
        var refused = RecordingCandidate("refused");
        var feedback = new WaveFeedback { TrackId = refused.TrackId, Artist = refused.Artist };
        var profile = new WaveProfile([], [feedback], [refused.TrackId], [], Now, [refused], [new(refused, true)]);
        var copy = refused with { TrackId = "copy" };

        var selected = profile.Pick([new WaveRanking(1, [refused, copy, Song("other")])], [], [], 2);

        selected.Should().Equal("other");
    }

    [Test]
    public void TasteScore_PreservesArtistPreference_WhenTheExampleSongIsAlreadyLiked()
    {
        var liked = Song("liked", "Mira");
        WaveTaste[] taste = [new(liked, true, ArtistOnly: true)];

        var profile = new WaveProfile([], [], [liked.TrackId], [], Now, [liked], taste);

        profile.TasteScore(Song("other", "Mira - Topic")).Should().BePositive();
        profile.Preference(liked.TrackId).Should().Be(3);
    }

    [Test]
    public void TasteScore_FadesWithoutAddingFamiliarSongs_WhenListeningHistoryGrows()
    {
        WaveTaste[] taste = [new(Song("seed", "Mira"), true, ArtistOnly: true)];
        var history = Enumerable.Range(0, 10).Select(i => Listen($"recent{i}", 120_000)).ToArray();
        var first = new WaveProfile([], [], [], [], Now, taste: taste);
        var later = new WaveProfile(history, [], [], [], Now, taste: taste);
        var related = Song("discovery", "Mira - Topic");

        first.TasteScore(related).Should().BePositive();
        later.TasteScore(related).Should().Be(first.TasteScore(related) / 2);
        first.Preference(related.TrackId).Should().Be(0);
        first.Preference("seed").Should().Be(0);
    }

    [Test]
    public void Preference_UsesElapsedAudioAndRecency_InsteadOfSeekPosition()
    {
        var almostSkipped = Listen("a", 29_999);
        var full = Listen("b", 180_000);
        var old = Listen("c", 180_000, age: 30);

        var profile = new WaveProfile([almostSkipped, full, old], [], [], [], Now);

        profile.Preference("a").Should().Be(0);
        profile.Preference("b").Should().Be(2);
        profile.Preference("c").Should().Be(1);
    }

    [Test]
    public void Preference_CapsCreditAtTenMinutes_ForLongMixes()
    {
        var mix = Listen("mix", 600_000, mix: true);
        var longer = Listen("longer", 3_600_000, mix: true);

        var profile = new WaveProfile([mix, longer], [], [], [], Now);

        profile.Preference("mix").Should().Be(2);
        profile.Preference("longer").Should().Be(2);
    }

    private static WaveCandidate Song(string id, string? artist = null) => new(id, artist ?? id, TrackKinds.Music);

    private static WaveCandidate RecordingCandidate(string id) =>
        Song(id) with { Recording = new Recording(id, "Sun", 180_000) };

    private static Listening Listen(string trackId, long listened, int age = 0, bool mix = false)
    {
        var row = new Listening
        {
            Title = trackId,
            Artist = "Artist",
            TrackId = trackId,
            SourceId = "source_" + trackId,
            StartedAt = Now.AddDays(-age),
            DurationMs = mix ? 7_200_000 : 180_000,
            Kind = mix ? TrackKinds.Mix : TrackKinds.Music
        };
        row.TryUpdate(0, row.DurationMs, listened);

        return row;
    }
}
