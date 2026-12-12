using AwesomeAssertions;
using Musx.Core.Entities;
using Musx.Core.Playback;
using NUnit.Framework;

namespace Musx.Core.Tests.Playback;

[TestFixture]
public sealed class WaveProfileTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-12T12:00:00Z");

    [Test]
    public void Pick_BlendsTwoFamiliarTracksWithThreeDiscoveries_WhenBothPoolsAreLarge()
    {
        var profile = new WaveProfile([], [], ["a", "b", "c"], [], Now);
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
        var profile = new WaveProfile([], [], ["talk", "b", "a"], [], Now);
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
        var profile = new WaveProfile([], [], [], [], Now);
        WaveCandidate[] candidates = [Song("a", "Mira"), Song("b", "MIRA"), Song("c", "Zoë")];

        var tracks = profile.Pick([new WaveRanking(1, candidates)], [], [], 3);

        tracks.Should().Equal("a", "c", "b");
    }

    [Test]
    public void Pick_SuppressesArtistAndExcludesTrack_AfterEarlySkipOrFeedback()
    {
        var feedback = new WaveFeedback { TrackId = "b", Artist = "Bee" };
        var profile = new WaveProfile([], [feedback], ["a", "b"], [Song("a", "Ash")], Now);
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
        var profile = new WaveProfile([], [], [], [], Now);
        var first = new WaveRanking(1, [Song("a"), Song("a"), Song("shared")]);
        var second = new WaveRanking(1, [Song("b"), Song("shared")]);

        var tracks = profile.Pick([first, second], [], [], 5);

        tracks.Should().Equal("shared", "a", "b");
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
