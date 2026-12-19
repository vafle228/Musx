using AwesomeAssertions;
using Musx.Core.Entities;
using Musx.Core.Playback;
using NUnit.Framework;
using static Musx.Core.Tests.Playback.Fixtures.WaveData;

namespace Musx.Core.Tests.Playback;

[TestFixture]
public sealed class WaveIntervalTests
{
    [TestCase(49, true)]
    [TestCase(50, false)]
    public void Protected_CountsDistinctRecordingsAcrossModesAndMoods_AfterSkip(int count, bool blocked)
    {
        var first = Play("song", 5_000, skipped: true);
        var history = Intervening(count).Prepend(first).Concat(Intervening(count));
        var profile = new WaveProfile(history, [], [], [], Now,
            mode: WaveModes.Discovery, modeSince: Now, moodSince: Now);

        var selected = profile.Pick([new(1, [Song("song")])], [], [], 1);

        profile.Protected(Song("song")).Should().Be(blocked);
        selected.Length.Should().Be(blocked ? 0 : 1);
    }

    [Test]
    public void Protected_RestartsGap_WhenListenerSelectsTheSameSongAgain()
    {
        var history = Intervening(49).Prepend(Play("song"))
            .Append(Play("song", 1_000, chosen: true)).Append(Play("final"));

        var profile = new WaveProfile(history, [], [], [], Now);

        profile.Protected(Song("song")).Should().BeTrue();
    }

    [Test]
    public void Protected_SharesGapAcrossPlatforms_ExceptForRemixes()
    {
        var song = Play("ym:1", artist: "Луна", title: "Свет");
        var youtube = Song("yt", "Луна - Topic") with
        {
            Recording = Recording.Identify("Луна - Topic", "Луна — Свет (Official Audio)", 182_000, TrackKinds.Music)
        };
        var remix = Song("remix", "Луна") with
        {
            Recording = Recording.Identify("Луна", "Свет (Remix)", 180_000, TrackKinds.Music)
        };
        var profile = new WaveProfile(Intervening(49).Prepend(song), [], [], [], Now);

        var selected = profile.Pick([new(2, [youtube, remix])], [], [], 2);

        selected.Should().Equal("remix");
        profile.Category(youtube).Should().Be(WaveCategories.Familiar);
    }

    [TestCase(29_999, 180_000, true)]
    [TestCase(30_000, 180_000, false)]
    [TestCase(14_999, 15_000, true)]
    [TestCase(15_000, 15_000, false)]
    public void Protected_RequiresElapsedAudio_ForTheFiftiethRecording(int listened, int duration, bool blocked)
    {
        var history = Intervening(49).Prepend(Play("song"))
            .Append(Play("copy", artist: "other0", title: "other0 (Audio)"))
            .Append(Play("silent", 0))
            .Append(Play("manual", listened, duration: duration, chosen: true));

        var profile = new WaveProfile(history, [], [], [], Now);

        profile.Protected(Song("song")).Should().Be(blocked);
    }

    [Test]
    public void Pick_StopsWhenOnlySkipsRemain_EvenWhenRelaxed()
    {
        var tracks = Enumerable.Range(0, 50).Select(i => Song($"skip{i}")).ToArray();
        var history = tracks.Select(track => Play(track.TrackId, 5_000, skipped: true));
        var profile = new WaveProfile(history, [], [], [], Now);

        var selected = profile.Pick([new(1, tracks)], [], [], 5, relax: true);

        selected.Should().BeEmpty();
    }

    [Test]
    public void Pick_RelaxesOldestFirst_OnlyAfterAnotherSongAndWithoutExplicitRejections()
    {
        Listening[] history = [Play("rejected"), Play("old"), Play("newer"), Play("current")];
        WaveFeedback[] feedback = [new() { TrackId = "rejected", Artist = "rejected" }];
        var profile = new WaveProfile(history, feedback, ["newer"], [], Now);
        var source = new WaveRanking(1, history.Select(row => Song(row.TrackId)).Reverse().Append(Song("fresh")));

        var strict = profile.Pick([source], [], [], 5);
        var relaxed = profile.Pick([source], [], [], 5, relax: true);

        strict.Should().Equal("fresh");
        relaxed.Should().Equal("fresh", "old", "newer");
    }
}
