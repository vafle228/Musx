using AwesomeAssertions;
using Musx.Core.Entities;
using Musx.Core.Playback;
using NUnit.Framework;
using static Musx.Core.Tests.Playback.Fixtures.WaveData;

namespace Musx.Core.Tests.Playback;

[TestFixture]
public sealed class WaveHistoryTests
{
    [TestCase(29_999, 1, false, false, false)]
    [TestCase(30_000, 1, true, false, false)]
    [TestCase(30_000, 2, true, true, true)]
    [TestCase(119_999, 1, true, false, false)]
    [TestCase(120_000, 1, true, true, false)]
    public void Category_DistinguishesFamiliarityFromInterest_ForSongs(
        int listened, int times, bool candidate, bool familiar, bool confirmed)
    {
        var history = Enumerable.Range(0, times).Select(_ => Play("song", listened, duration: 240_000));

        var profile = new WaveProfile(history, [], [], [], Now);

        (profile.Preference("song") > 0).Should().Be(candidate);
        profile.Confirmed(Song("song")).Should().Be(confirmed);
        profile.Category(Song("song")).Should().Be(familiar ? WaveCategories.Familiar : WaveCategories.New);
    }

    [TestCase(119_999, 1, false, false, false)]
    [TestCase(120_000, 1, true, false, false)]
    [TestCase(120_000, 2, true, false, true)]
    [TestCase(299_999, 1, true, false, false)]
    [TestCase(300_000, 1, true, true, false)]
    public void Category_RequiresFiveMinutes_ForLongMixes(
        int listened, int times, bool candidate, bool familiar, bool confirmed)
    {
        var history = Enumerable.Range(0, times)
            .Select(_ => Play("mix", listened, duration: 7_200_000, kind: TrackKinds.Mix));

        var profile = new WaveProfile(history, [], [], [], Now);

        (profile.Preference("mix") > 0).Should().Be(candidate);
        profile.Confirmed(Song("mix")).Should().Be(confirmed);
        profile.Category(Song("mix")).Should().Be(familiar ? WaveCategories.Familiar : WaveCategories.New);
    }

    [Test]
    public void Category_PreservesOldFamiliarityAndLikes_BeyondThePreviousHistoryLimits()
    {
        var history = Intervening(201).Prepend(Play("old", start: Now.AddYears(-1)));
        var likes = Enumerable.Range(0, 101).Select(i => $"like{i}").Prepend("favorite");
        var example = new WaveTaste(Song("example"), true);

        var profile = new WaveProfile(history, [], likes, [], Now, taste: [example]);

        profile.Category(Song("old")).Should().Be(WaveCategories.Familiar);
        profile.Category(Song("favorite")).Should().Be(WaveCategories.Favorite);
        profile.Category(Song("example")).Should().Be(WaveCategories.New);
    }

    [TestCase(false, 180_000, false)]
    [TestCase(true, 30_000, false)]
    [TestCase(true, 180_000, true)]
    public void Confirmed_RequiresExplicitChoiceAndFullAudio_ForOnePlay(bool chosen, int listened, bool confirmed)
    {
        var history = Play("song", listened, chosen: chosen, ended: true);

        var profile = new WaveProfile([history], [], [], [], Now);

        profile.Confirmed(Song("song")).Should().Be(confirmed);
    }

    [TestCase(false, true)]
    [TestCase(true, false)]
    public void Confirmed_CombinesTwoHalvesOnlyWhenContinuingTheSameCycle(bool loop, bool confirmed)
    {
        var first = Play("song", 90_000, entry: "same", chosen: true, ended: loop);
        var second = Play("song", 90_000, entry: "same", ended: true);

        var profile = new WaveProfile([first, second], [], [], [], Now);

        profile.Confirmed(Song("song")).Should().Be(confirmed);
    }

    [TestCase(179_980, true, null, null, true)]
    [TestCase(179_980, false, null, null, false)]
    [TestCase(178_900, true, null, null, false)]
    [TestCase(178_900, true, null, 178_900L, true)]
    [TestCase(180_000, true, 90_000L, null, false)]
    public void Confirmed_ChecksCoverageAtNaturalEnd(
        int listened, bool ended, long? covered, long? duration, bool confirmed)
    {
        var song = Play("song", listened, chosen: true);
        song.TryUpdate(1, listened, listened, ended, playedRangesMs: [0, covered ?? listened], mediaDurationMs: duration);

        var profile = new WaveProfile([song], [], [], [], Now);

        profile.Confirmed(Song("song")).Should().Be(confirmed);
    }

    [TestCase(0, 90_000, true)]
    [TestCase(90_000, 180_000, false)]
    [TestCase(20_000, 110_000, false)]
    public void Confirmed_DoesNotCountAnOverlapTwice_WhenContinuingOnAnotherDevice(int from, int to, bool confirmed)
    {
        var first = Play("song", 90_000, entry: "same", chosen: true);
        var resumed = Play("song", 90_000, entry: "same");
        first.TryUpdate(1, to, 90_000, playedRangesMs: [from, to]);
        resumed.TryUpdate(1, 180_000, 90_000, ended: true, playedRangesMs: [90_000, 180_000]);

        var profile = new WaveProfile([first, resumed], [], [], [], Now);

        profile.Confirmed(Song("song")).Should().Be(confirmed);
    }

    [TestCase(19_900, true, false)]
    [TestCase(19_900, false, true)]
    [TestCase(19_799, true, true)]
    public void Protected_RequiresTheWholeShortSongForTheFiftiethListen(int listened, bool ended, bool expected)
    {
        var song = Play("short", listened, duration: 20_000, ended: ended);
        var history = Intervening(49).Prepend(Play("first")).Append(song);

        var profile = new WaveProfile(history, [], [], [], Now);

        profile.Protected(Song("first")).Should().Be(expected);
    }

    [Test]
    public void Protected_IgnoresPartialLoopsOfAShortSong_EvenAfterThirtySeconds()
    {
        var loops = Enumerable.Range(0, 3).Select(_ => Play("short", 10_000, duration: 20_000, entry: "same", ended: true));
        var history = Intervening(49).Prepend(Play("first")).Concat(loops);

        var profile = new WaveProfile(history, [], [], [], Now);

        profile.Protected(Song("first")).Should().BeTrue();
    }

    [TestCase(600_000, false)]
    [TestCase(7_200_000, true)]
    public void Confirmed_RequiresTheFullMixForExplicitSelection_EvenWhenWeightIsCapped(int listened, bool confirmed)
    {
        var mix = Play("mix", listened, chosen: true, ended: true, kind: TrackKinds.Mix, duration: 7_200_000);

        var profile = new WaveProfile([mix], [], [], [], Now);

        profile.Preference("mix").Should().Be(2);
        profile.Confirmed(Song("mix")).Should().Be(confirmed);
    }

    [Test]
    public void Confirmed_CombinesOnlyActualAudioAcrossAPause_EvenIfThePositionReachedTheEnd()
    {
        var first = Play("song", 35_000, start: Now.AddHours(-3), last: Now.AddHours(-3), entry: "same", chosen: true);
        var resumed = Play("song", 35_000, start: Now, last: Now, entry: "same", ended: true);

        var profile = new WaveProfile([resumed, first], [], [], [], Now, moodSince: Now.AddHours(-1));

        profile.LastSoundAt.Should().Be(Now);
        profile.CurrentWeight.Should().Be(0);
        profile.Category(Song("song")).Should().Be(WaveCategories.New);
        profile.Confirmed(Song("song")).Should().BeFalse();
        profile.Protected(Song("song")).Should().BeTrue();
    }

    [Test]
    public void Confirmed_CountsSeparateWaveStarts_WhenTheSongHasDifferentQueueEntries()
    {
        var first = Play("song", 35_000, entry: "first");
        var next = Play("song", 35_000, entry: "second");

        var profile = new WaveProfile([first, next], [], [], [], Now);

        profile.Category(Song("song")).Should().Be(WaveCategories.Familiar);
        profile.Confirmed(Song("song")).Should().BeTrue();
    }

    [Test]
    public void Confirmed_CountsOneSignal_WhenContinuingOnAnotherDeviceOrRepeatingAutomatically()
    {
        Listening[] history =
        [
            Play("continued", 35_000, entry: "entry", duration: 240_000),
            Play("continued", 35_000, entry: "entry", duration: 240_000),
            Play("loop", entry: "repeat", ended: true),
            Play("loop", entry: "repeat", ended: true)
        ];

        var profile = new WaveProfile(history, [], [], [], Now);

        profile.Category(Song("continued")).Should().Be(WaveCategories.New);
        profile.Preference("continued").Should().BePositive();
        profile.Confirmed(Song("continued")).Should().BeFalse();
        profile.Confirmed(Song("loop")).Should().BeFalse();
        profile.Preference("loop").Should().Be(2);
        profile.CurrentWeight.Should().BeApproximately(0.06, 1e-10);
    }

    [TestCase(1, 1, true)]
    [TestCase(1, 2, false)]
    [TestCase(2, 4, true)]
    [TestCase(2, 5, false)]
    public void Preference_ResetsOnlyTheInterest_AfterConsecutiveSkips(int times, int skips, bool retainsInterest)
    {
        var history = Enumerable.Range(0, times).Select(_ => Play("song"))
            .Concat(Enumerable.Range(0, skips).Select(_ => Play("song", 5_000, skipped: true)));

        var profile = new WaveProfile(history, [], [], [], Now);
        var liked = new WaveProfile(history, [], ["song"], [], Now);

        (profile.Preference("song") > 0).Should().Be(retainsInterest);
        profile.Category(Song("song")).Should().Be(WaveCategories.Familiar);
        liked.Preference("song").Should().Be(profile.Preference("song") + 3);
    }

    [Test]
    public void Confirmed_RestartsFromOneSignal_AfterFiveSkipsAndReturn()
    {
        var history = Enumerable.Range(0, 5).Select(_ => Play("song", 5_000, skipped: true))
            .Prepend(Play("song", chosen: true, ended: true)).Append(Play("song"));

        var returned = new WaveProfile(history, [], [], [], Now);
        var confirmed = new WaveProfile(history.Append(Play("song")), [], [], [], Now);

        returned.Preference("song").Should().Be(2);
        returned.Confirmed(Song("song")).Should().BeFalse();
        confirmed.Confirmed(Song("song")).Should().BeTrue();
    }

    [Test]
    public void Confirmed_BreaksTheSkipStreak_WhenAnotherMeaningfulListenIntervenes()
    {
        var history = Enumerable.Range(0, 4).Select(_ => Play("song", 5_000, skipped: true))
            .Prepend(Play("song", chosen: true, ended: true)).Append(Play("song"))
            .Append(Play("song", 5_000, skipped: true));

        var profile = new WaveProfile(history, [], [], [], Now);

        profile.Confirmed(Song("song")).Should().BeTrue();
    }

    [TestCase(120_000, false)]
    [TestCase(299_999, false)]
    [TestCase(300_000, true)]
    public void Confirmed_RequiresFiveMinutesToResetTheSkipStreak_ForLongMixes(int listened, bool confirmed)
    {
        var full = Play("mix", 7_200_000, duration: 7_200_000, kind: TrackKinds.Mix, chosen: true, ended: true);
        var skip = Play("mix", 5_000, duration: 7_200_000, kind: TrackKinds.Mix, skipped: true);
        var replay = Play("mix", listened, duration: 7_200_000, kind: TrackKinds.Mix);
        var history = Enumerable.Repeat(skip, 4).Prepend(full).Append(replay).Append(skip);

        var profile = new WaveProfile(history, [], [], [], Now);

        profile.Confirmed(Song("mix")).Should().Be(confirmed);
        (profile.Preference("mix") > 0).Should().Be(confirmed);
    }

    [Test]
    public void Preference_StartsANewSkipStreak_WhenAMixReturnsAfterLosingInterest()
    {
        var candidate = Play("mix", 120_000, duration: 7_200_000, kind: TrackKinds.Mix);
        var skip = Play("mix", 5_000, duration: 7_200_000, kind: TrackKinds.Mix, skipped: true);

        var profile = new WaveProfile([candidate, skip, skip, candidate, skip], [], [], [], Now);

        profile.Preference("mix").Should().BePositive();
        profile.Confirmed(Song("mix")).Should().BeFalse();
    }
}
